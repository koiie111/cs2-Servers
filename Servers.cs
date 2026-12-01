using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API.Modules.Timers;
using Microsoft.Extensions.Logging;
using Servers.Config;
using Servers.Services;

using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace Servers;

public partial class Servers : BasePlugin, IPluginConfig<PluginConfig>
{
    public override string ModuleName => "Servers";
    public override string ModuleVersion => "1.3.0";
    public override string ModuleAuthor => "TICHOJEBEC";

    public PluginConfig Config { get; set; } = new();

    private readonly HashSet<string> _registered = new(StringComparer.OrdinalIgnoreCase);
    private RuntimeState? _state;
    private Timer? _advertTimer;
    private int _mapGeneration;
    private CultureInfo _chatCulture = CultureInfo.InvariantCulture;

    private sealed class RuntimeState(PluginConfig config, Localization localization, CultureInfo chatCulture)
    {
        private readonly CancellationTokenSource _lifetime = new();

        public BrowserEndpoint[] Endpoints { get; } = config.Servers.Select((endpoint, index) =>
            new BrowserEndpoint(index, BrowserModel.Clean(endpoint.Name), endpoint.Address, endpoint.AliaseAdress, endpoint.Port, endpoint.Mode)).ToArray();
        public bool CountBots { get; } = config.CountBots;
        public string Header { get; } = Chat.ApplyColors($"{config.ChatPrefix} {localization["Servers.Header"]}") + Chat.DefaultColor;
        public string OnlineFormat { get; } = Chat.ApplyColors($"{config.ChatPrefix} {localization["Servers.Line.Online"]}");
        public Localization Localization { get; } = localization;
        public ServerQuery Query { get; } = new(config.QueryTimeoutMs, config.CacheTtlSeconds);
        private readonly object _snapshotGate = new();
        private Task<BrowserSnapshot>? _snapshotTask;
        private long _snapshotAt;
        private BrowserSnapshot? _snapshot;

        public Task<BrowserSnapshot> SnapshotAsync()
        {
            lock (_snapshotGate)
            {
                if (_snapshotTask is { IsCompleted: false }) return _snapshotTask;
                if (_snapshot != null && config.CacheTtlSeconds > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_snapshotAt).TotalSeconds <= config.CacheTtlSeconds)
                    return Task.FromResult(_snapshot);
                return _snapshotTask = Task.Run(async () =>
                {
                    var results = await Task.WhenAll(Endpoints.Select(e => Query.QueryAsync(e.Address, e.Port, Token))).ConfigureAwait(false);
                    Token.ThrowIfCancellationRequested();
                    var snapshot = BrowserModel.Snapshot(Endpoints, results, CountBots);
                    lock (_snapshotGate)
                    {
                        _snapshot = snapshot;
                        _snapshotAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    }
                    return snapshot;
                }, Token);
            }
        }

        public CancellationToken Token => _lifetime.Token;

        public async Task StopAsync()
        {
            // Keep Token readable by late completion handlers after cancellation. No wait handle
            // is allocated; the source is collected with this retired immutable runtime.
            await _lifetime.CancelAsync().ConfigureAwait(false);
        }

        public int ShownPlayers(ServerQuery.QueryResult result) =>
            CountBots ? result.Players : Math.Max(0, result.Players - result.Bots);

        public string FormatLine(int index, BrowserEndpoint endpoint, ServerQuery.QueryResult result, bool advert)
        {
            var address = string.IsNullOrEmpty(endpoint.AliaseAdress) ? endpoint.Address : endpoint.AliaseAdress;
            if (address.Contains(':') && !address.StartsWith('[')) address = "[" + address + "]";
            address = BrowserModel.Clean(address);
            var line = string.Format(chatCulture, OnlineFormat, index, endpoint.Name, BrowserModel.Clean(result.Map),
                ShownPlayers(result), result.MaxPlayers, address, endpoint.Port);
            // The broadcast path also expands color tokens from substituted values.
            return (advert ? Chat.ApplyColors(line) : line) + Chat.DefaultColor;
        }
    }

    public void OnConfigParsed(PluginConfig config)
    {
        NormalizeConfig(config);
        Config = config;
    }

    private static void NormalizeConfig(PluginConfig config)
    {
        config.QueryTimeoutMs = Math.Clamp(config.QueryTimeoutMs, 200, 5000);
        config.CacheTtlSeconds = Math.Clamp(config.CacheTtlSeconds, 0, 30);
        config.AdvertIntervalSeconds = Math.Clamp(config.AdvertIntervalSeconds, 0, 3600);
        config.HudTimeoutSeconds = Math.Clamp(config.HudTimeoutSeconds, 10, 300);

        if (string.IsNullOrWhiteSpace(config.ChatPrefix)
            || config.ChatPrefix.Contains("Servers", StringComparison.OrdinalIgnoreCase)
            || config.ChatPrefix.Contains("Сервера", StringComparison.OrdinalIgnoreCase)
            || config.ChatPrefix.Contains("!servers", StringComparison.OrdinalIgnoreCase))
        {
            config.ChatPrefix = " {green}[!servers]{default}";
        }
        if (config.CommandNames is not { Length: > 0 }) config.CommandNames = new[] { "servers" };
        if (string.IsNullOrWhiteSpace(config.Language)) config.Language = "en";

        config.Servers ??= new List<ServerEndpoint>();

        foreach (var endpoint in config.Servers)
        {
            if (string.IsNullOrWhiteSpace(endpoint.Name)) endpoint.Name = "Server";
            if (string.IsNullOrWhiteSpace(endpoint.Address)) throw new ArgumentException($"Server '{endpoint.Name}' has empty Address.");
            endpoint.AliaseAdress ??= "";
            endpoint.Mode ??= "";
            if (endpoint.Port is < 1 or > 65535) throw new ArgumentException($"Server '{endpoint.Name}' has invalid Port: {endpoint.Port}");
        }
    }

    public override void Load(bool hotReload)
    {
        _chatCulture = CultureInfo.CurrentCulture;
        if (Config.EnablePanoramaHud) WarmHudCode();
        var state = CreateState(Config);
        foreach (var name in Config.CommandNames)
        {
            if (!string.IsNullOrWhiteSpace(name) && _registered.Add(name))
                AddCommand(name, "Shows the list of servers", OnCmdServers);
            if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("css_", StringComparison.OrdinalIgnoreCase) && _registered.Add("css_" + name))
                AddCommand("css_" + name, "Shows the list of servers", OnCmdServers);
        }

        ApplyConfig(Config, state);
        LoadHud();
        RegisterListener<Listeners.OnMapEnd>(() => { _mapGeneration++; ResetHud(); });
    }

    public override void Unload(bool hotReload)
    {
        StopAdvertTimer();
        ResetHud();
        var previous = _state;
        _state = null;
        if (previous != null) _ = StopStateAsync(previous);
    }

    private RuntimeState CreateState(PluginConfig config)
    {
        var localization = new Localization(Path.Combine(ModuleDirectory, "lang"), config.Language);
        var state = new RuntimeState(config, localization, _chatCulture);
        // Exercise the configured prefix and template with the same argument types used for live replies.
        var endpoint = state.Endpoints.FirstOrDefault() ?? new BrowserEndpoint(0, "Server", "localhost", "", 27015, "");
        state.FormatLine(1, endpoint, new ServerQuery.QueryResult(), advert: false);
        return state;
    }

    private void ApplyConfig(PluginConfig config, RuntimeState state)
    {
        var previous = _state;
        ResetHud(destroySurface: !config.EnablePanoramaHud);
        Config = config;
        _state = state;
        RestartAdvertTimer();
        if (config.EnablePanoramaHud && !_surface.NativeReady) PrepareHudNative();
        ScheduleHudPreparation();
        if (previous != null) _ = StopStateAsync(previous);
    }

    private async Task StopStateAsync(RuntimeState state)
    {
        try
        {
            await state.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not cancel pending Servers requests");
        }
    }

    private void StopAdvertTimer()
    {
        if (_advertTimer is not { } timer) return;
        timer.Kill();
        Timers.Remove(timer);
        _advertTimer = null;
    }

    private void RestartAdvertTimer()
    {
        StopAdvertTimer();
        if (Config.AdvertIntervalSeconds > 0)
            _advertTimer = AddTimer(Config.AdvertIntervalSeconds, () => QueueResponse(null, null), TimerFlags.REPEAT);
    }

    private void OnCmdServers(CCSPlayerController? caller, CommandInfo info)
    {
        if (!Chat.ValidateCaller(caller) || caller!.UserId is not int userId) return;
        if (!Config.EnablePanoramaHud || !OpenHud(caller)) QueueResponse(caller.Slot, userId);
    }

    private void QueueResponse(int? slot, int? userId)
    {
        if (_state is not { } state) return;
        var token = state.Token;
        var mapGeneration = _mapGeneration;

        _ = Task.Run(async () =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var snapshot = await state.SnapshotAsync().ConfigureAwait(false);
                var results = snapshot.Entries.Select(e => e.Result).ToArray();
                token.ThrowIfCancellationRequested();

                if (slot is int playerSlot)
                {
                    var lines = new List<string>(results.Length + 1) { state.Header };
                    for (var i = 0; i < results.Length; i++)
                    {
                        if (results[i].Ok)
                            lines.Add(state.FormatLine(i + 1, state.Endpoints[i], results[i], advert: false));
                    }

                    Server.NextFrame(() =>
                    {
                        if (_state != state || _mapGeneration != mapGeneration) return;
                        var player = Utilities.GetPlayerFromSlot(playerSlot);
                        if (!Chat.ValidateCaller(player) || player!.UserId != userId) return;
                        foreach (var line in lines) player.PrintToChat(line);
                    });
                }
                else
                {
                    var online = Enumerable.Range(0, results.Length)
                        .Where(i => results[i].Ok && state.ShownPlayers(results[i]) > 0)
                        .ToArray();
                    if (online.Length == 0) return;
                    var pick = online[Random.Shared.Next(online.Length)];
                    var line = state.FormatLine(0, state.Endpoints[pick], results[pick], advert: true);

                    Server.NextFrame(() =>
                    {
                        if (_state == state && _mapGeneration == mapGeneration)
                            Server.PrintToChatAll(line);
                    });
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Could not prepare the Servers chat response");
            }
        });
    }

    [ConsoleCommand("servers_reload_config", "Reloads the Servers plugin config")]
    [RequiresPermissions("@css/root")]
    public void OnReloadConfig(CCSPlayerController? player, CommandInfo cmd)
    {
        var candidate = new PluginConfig();
        RuntimeState state;
        try
        {
            candidate.Reload();
            NormalizeConfig(candidate);
            state = CreateState(candidate);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not reload the Servers configuration");
            cmd.ReplyToCommand("Could not reload the Servers configuration. See the server log.");
            return;
        }

        ApplyConfig(candidate, state);
        cmd.ReplyToCommand(state.Localization["Servers.Reload.Done"]);
    }

    [ConsoleCommand("servers_reset_config", "Writes the active Servers configuration to disk")]
    [RequiresPermissions("@css/root")]
    public void OnResetConfig(CCSPlayerController? player, CommandInfo cmd)
    {
        Config.Update();
        RestartAdvertTimer();
        cmd.ReplyToCommand(_state!.Localization["Servers.Reset.Done"]);
    }
}

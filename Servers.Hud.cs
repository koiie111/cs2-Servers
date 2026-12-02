using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Extensions;
using Microsoft.Extensions.Logging;
using Servers.Services;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace Servers;

public partial class Servers
{
    private readonly PanoramaSurface _surface = new();
    private readonly Dictionary<int, HudViewer> _viewers = [];
    private readonly Queue<int> _drawQueue = [];
    private readonly HashSet<int> _drawQueued = [];
    private readonly Dictionary<int, int> _confirmedUsers = [];
    private long _opening;
    private bool _drawScheduled;
    private bool _recoverScheduled;
    private long _hudGeneration;
    private long _preparedGeneration = -1;
    private long _preparationQueuedGeneration = -1;
    private bool _managedHudPrepared;

    private sealed class HudViewer(int slot, int userId, int map, long opening, RuntimeState runtime)
    {
        internal int Slot { get; } = slot;
        internal int UserId { get; } = userId;
        internal int Map { get; } = map;
        internal long Opening { get; } = opening;
        internal RuntimeState Runtime { get; } = runtime;
        internal long Revision;
        internal long AppliedRevision;
        internal long Query;
        internal bool Pending;
        internal bool Captured;
        internal BrowserSelection Selection = new();
        internal BrowserSnapshot? Snapshot;
        internal BrowserSnapshot? DrawnSnapshot;
        internal BrowserEntry[] Rows = [];
        internal BrowserProjectionWorker Worker = null!;
        internal PanoramaSurface.View? View;
        internal BrowserProjection? Drawing;
        internal Queue<PanoramaSurface.Write>? Writes;
        internal Timer? Timeout;
        internal string Notice = "";
    }

    private void LoadHud()
    {
        RegisterListener<Listeners.OnMapStart>(_ => ScheduleHudPreparation());
        RegisterListener<Listeners.OnCustomHudClicked>(OnHudClick);
        RegisterListener<Listeners.OnClientDisconnect>(slot => { CloseHud(slot); _confirmedUsers.Remove(slot); });
        RegisterEventHandler<EventPlayerDisconnect>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } player) { CloseHud(player.Slot); _confirmedUsers.Remove(player.Slot); }
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            // A disconnected controller may already have vanished when its listener fires.
            // Clear retained native slot state before a new occupant can see the old root.
            if (ev.Userid is { IsValid: true } player && !_viewers.ContainsKey(player.Slot)) _surface.For(player)?.Hide(player);
            return HookResult.Continue;
        });
        RegisterListener<Listeners.OnEntityDeleted>(entity =>
        {
            if (_viewers.Count == 0 || !_surface.Matches(entity)) return;
            _surface.Forget();
            foreach (var viewer in _viewers.Values) viewer.View = null;
            ScheduleRecovery();
        });
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            if (_viewers.Count > 0) ScheduleRecovery();
            return HookResult.Continue;
        });
    }

    private void WarmHudCode()
    {
        if (_managedHudPrepared) return;
        _managedHudPrepared = true;
        // JIT only: do not invoke a controller, capture input, query A2S or find players. This runs
        // at Load, before normal commands can arrive, rather than charging the first open for it.
        try
        {
            Prepare(typeof(Servers), ["OnCmdServers", "OpenHud", "Attach", "Resolve", "RequestSnapshot", "Redraw", "RenewTimeout", "CloseHud", "TryViewer", "ProjectionReady", "DrainDraws", "EnqueueDraw", "ScheduleDrain", "DeliverSnapshotAsync"]);
            Prepare(typeof(PanoramaSurface), ["PrepareNativeFunctions", "Ensure", "For", "get_Ready", "Owns"]);
            Prepare(typeof(PanoramaSurface.View), ["Hide", "Capture", "Captures", "Diff", "Apply", "get_Valid"]);
            Prepare(typeof(RuntimeState), ["SnapshotAsync", "get_Token"]);
            Prepare(typeof(BrowserProjectionWorker), ["Queue"]);
            Prepare(typeof(CCSCustomHudLayoutExtensions), ["IsInputCaptureEnabled", "SetInputCaptureEnabled", "SetHasClassForPlayer", "SetDialogVariableStringForPlayer"]);
            foreach (var constructor in typeof(HudViewer).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                RuntimeHelpers.PrepareMethod(constructor.MethodHandle);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or ArgumentException or InvalidOperationException)
        {
            Logger.LogDebug(ex, "Optional Servers HUD JIT preparation is unavailable; using normal lazy JIT");
        }

        static void Prepare(Type type, string[] names)
        {
            foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (method.ContainsGenericParameters || !names.Contains(method.Name, StringComparer.Ordinal)) continue;
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
                if (method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType is { ContainsGenericParameters: false } machine)
                    Prepare(machine, ["MoveNext", "SetStateMachine"]);
            }
        }
    }

    private void PrepareHudNative()
    {
        // Resolve SDK wrappers at Load/config activation, outside the later world-update/open
        // callbacks. This does not create an entity, scan players, capture input or query A2S.
        try { _surface.PrepareNativeFunctions(); }
        catch (Exception ex) { Logger.LogWarning(ex, "Could not prepare Servers HUD native functions; chat fallback remains available"); }
    }

    private void ScheduleHudPreparation()
    {
        if (!Config.EnablePanoramaHud || _state is not { } runtime) return;
        var generation = _hudGeneration;
        var map = _mapGeneration;
        if (_surface.Ready) { _preparedGeneration = generation; return; }
        if (_preparedGeneration == generation || _preparationQueuedGeneration == generation) return;
        _preparationQueuedGeneration = generation;
        // Unlike NextFrame this also runs while an empty server hibernates. One lifecycle task,
        // never a periodic warmup or player scan. The authored layout root remains hidden.
        Server.NextWorldUpdate(() =>
        {
            if (_hudGeneration != generation || _mapGeneration != map || _state != runtime || !Config.EnablePanoramaHud) return;
            _preparationQueuedGeneration = -1;
            if (!EntitySystem.IsInitialized) return; // O(1); GetGameRules would lazily enumerate entities.
            _preparedGeneration = generation;
            try { _surface.Ensure(); }
            catch (Exception ex) { Logger.LogWarning(ex, "Could not prepare hidden Servers HUD; opening can retry and fall back to chat"); }
        });
    }

    [ConsoleCommand("servers_chat", "Shows the reachable servers in private chat")]
    [ConsoleCommand("css_servers_chat", "Shows the reachable servers in private chat")]
    public void OnServersChat(CCSPlayerController? player, CommandInfo info)
    {
        if (!Chat.ValidateCaller(player) || player!.UserId is not int userId) return;
        CloseHud(player.Slot);
        QueueResponse(player.Slot, userId);
    }

    [ConsoleCommand("servers_close", "Closes the Servers HUD and releases input")]
    [ConsoleCommand("css_servers_close", "Closes the Servers HUD and releases input")]
    public void OnServersClose(CCSPlayerController? player, CommandInfo info)
    {
        if (Chat.ValidateCaller(player)) CloseHud(player!.Slot);
    }

    private CCSPlayerController? Resolve(HudViewer viewer)
    {
        if (_state != viewer.Runtime || _mapGeneration != viewer.Map || !_viewers.TryGetValue(viewer.Slot, out var current) || current != viewer) return null;
        var player = Utilities.GetPlayerFromSlot(viewer.Slot);
        return Chat.ValidateCaller(player) && player!.UserId == viewer.UserId ? player : null;
    }

    private bool Attach(HudViewer viewer, CCSPlayerController player)
    {
        if (!_surface.Ensure()) return false;
        viewer.View = _surface.For(player);
        if (viewer.View == null) return false;
        viewer.View.Hide(player);
        viewer.Captured = false;
        return true;
    }

    private bool BeginCapture(CCSPlayerController player, PanoramaSurface.View view)
    {
        if (Utilities.FindAllEntitiesByDesignerName<CCSCustomHudLayout>("custom_hud_layout")
            .Any(entity => entity.IsValid && !_surface.Owns(entity) && player.Slot < entity.PlayerLayoutStates.Count && entity.IsInputCaptureEnabled(player))) return false;
        return view.Capture(player, true);
    }

    private bool OpenHud(CCSPlayerController player)
    {
        if (_state is not { } runtime || player.UserId is not int userId) return false;
        if (_viewers.TryGetValue(player.Slot, out var existing) && Resolve(existing) != null)
        {
            // Repeated !servers is an idempotent open, including cold query bursts. It does not
            // destroy capture, restart the timer, spawn a worker or ask A2S for another snapshot.
            if (existing.View is { Valid: true } current && (!existing.Captured || current.Captures(player))) return true;
            if (!_surface.Ready) { ScheduleRecovery(); return true; }
            CloseHud(player.Slot);
            return false;
        }
        CloseHud(player.Slot);
        var viewer = new HudViewer(player.Slot, userId, _mapGeneration, ++_opening, runtime);
        _viewers[player.Slot] = viewer;
        var slot = viewer.Slot;
        var opening = viewer.Opening;
        // The worker receives only immutable requests and identifiers, never a controller/entity/view.
        viewer.Worker = new BrowserProjectionWorker(
            projection => Server.NextFrame(() => ProjectionReady(slot, userId, opening, projection)),
            exception => Server.NextFrame(() => ProjectionFailed(slot, userId, opening, exception)));
        try
        {
            if (!Attach(viewer, player)) { CloseHud(slot); return false; }
            RequestSnapshot(viewer);
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not open Servers HUD; using chat");
            CloseHud(slot);
            return false;
        }
    }

    private void RequestSnapshot(HudViewer viewer)
    {
        if (viewer.Pending) return;
        viewer.Pending = true;
        viewer.Notice = "";
        var query = ++viewer.Query;
        var slot = viewer.Slot;
        var userId = viewer.UserId;
        var opening = viewer.Opening;
        var runtime = viewer.Runtime;
        Redraw(viewer);
        _ = DeliverSnapshotAsync(slot, userId, opening, query, runtime);
    }

    private async Task DeliverSnapshotAsync(int slot, int userId, long opening, long query, RuntimeState runtime)
    {
        try
        {
            var snapshot = await runtime.SnapshotAsync().ConfigureAwait(false);
            runtime.Token.ThrowIfCancellationRequested();
            Server.NextFrame(() =>
            {
                if (!TryViewer(slot, userId, opening, out var viewer) || viewer.Query != query) return;
                viewer.Snapshot = snapshot;
                viewer.Pending = false;
                viewer.Notice = viewer.DrawnSnapshot == null ? "" : runtime.Localization["Hud.Updated"];
                Redraw(viewer);
            });
        }
        catch (OperationCanceledException) when (runtime.Token.IsCancellationRequested) { }
        catch (Exception ex) { Server.NextFrame(() => ProjectionFailed(slot, userId, opening, ex)); }
    }

    private bool TryViewer(int slot, int userId, long opening, out HudViewer viewer)
    {
        if (_viewers.TryGetValue(slot, out var found) && found.UserId == userId && found.Opening == opening && Resolve(found) != null)
        { viewer = found; return true; }
        viewer = null!;
        return false;
    }

    private void Redraw(HudViewer viewer)
    {
        viewer.Worker.Queue(new BrowserRequest(++viewer.Revision, viewer.Snapshot, viewer.Selection, viewer.Runtime.Localization, viewer.Pending, viewer.Notice));
    }

    private void ProjectionReady(int slot, int userId, long opening, BrowserProjection projection)
    {
        if (!TryViewer(slot, userId, opening, out var viewer) || projection.Revision != viewer.Revision) return;
        if (viewer.View is not { Valid: true }) { ScheduleRecovery(); return; }
        viewer.Drawing = projection;
        viewer.Writes = null;
        EnqueueDraw(slot);
    }

    private void ProjectionFailed(int slot, int userId, long opening, Exception exception)
    {
        if (!TryViewer(slot, userId, opening, out _)) return;
        Logger.LogWarning(exception, "Servers HUD failed; releasing input and using chat");
        CloseHud(slot);
        QueueResponse(slot, userId);
    }

    private void EnqueueDraw(int slot)
    {
        if (_drawQueued.Add(slot)) _drawQueue.Enqueue(slot);
        if (_drawScheduled) return;
        _drawScheduled = true;
        ScheduleDrain();
    }

    private void ScheduleDrain()
    {
        var generation = _hudGeneration;
        Server.NextFrame(() => { if (_hudGeneration == generation) DrainDraws(); });
    }

    private void DrainDraws()
    {
        _drawScheduled = false;
        var started = Stopwatch.GetTimestamp();
        var writes = 0;
        // One finite queue, round robin. No OnTick listener or idle timer. Bound native writes and
        // stop between writes at 0.20ms; one slow native call can still exceed that soft time cap.
        while (_drawQueue.TryDequeue(out var slot))
        {
            _drawQueued.Remove(slot);
            if (!_viewers.TryGetValue(slot, out var viewer) || Resolve(viewer) is not { } player) continue;
            if (viewer.View is not { Valid: true } view) { ScheduleRecovery(); continue; }
            if (viewer.Drawing is not { } drawing) continue;
            if (drawing.Revision != viewer.Revision) { viewer.Drawing = null; viewer.Writes = null; continue; }
            try
            {
                if (viewer.Captured && !view.Captures(player)) { CloseHud(slot); continue; }
                var pending = viewer.Writes ??= view.Diff(drawing);
                var viewerBudget = 8;
                while (pending.TryDequeue(out var write))
                {
                    view.Apply(player, write);
                    writes++;
                    if (--viewerBudget == 0 || writes >= 32 || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 0.20) break;
                }
                if (pending.Count == 0)
                {
                    if (!viewer.Captured)
                    {
                        if (!BeginCapture(player, view)) { CloseHud(slot); QueueResponse(slot, viewer.UserId); continue; }
                        viewer.Captured = true;
                        RenewTimeout(viewer);
                    }
                    viewer.Selection = drawing.Selection;
                    viewer.Rows = drawing.Rows;
                    viewer.DrawnSnapshot = viewer.Snapshot;
                    viewer.AppliedRevision = drawing.Revision;
                    viewer.Drawing = null;
                    viewer.Writes = null;
                }
                else if (_drawQueued.Add(slot)) _drawQueue.Enqueue(slot);
            }
            catch (Exception ex) { ProjectionFailed(slot, viewer.UserId, viewer.Opening, ex); }
            if (writes >= 32 || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 0.20) break;
        }
        if (_drawQueue.Count > 0 && !_drawScheduled) { _drawScheduled = true; ScheduleDrain(); }
    }

    private void OnHudClick(CCSPlayerController player, CCSCustomHudLayout layout, string buttonId)
    {
        if (!Chat.ValidateCaller(player) || !_surface.Owns(layout) || !_viewers.TryGetValue(player.Slot, out var viewer) || Resolve(viewer) == null || viewer.View is not { } view || !view.Captures(player)) return;
        if (buttonId is "sb_close" or "sb_play")
        {
            _confirmedUsers[player.Slot] = viewer.UserId;
            CloseHud(player.Slot);
            return;
        }
        // Bind actions to a completely drawn projection; a partially applied page must not select
        // a row that was visible under a different endpoint binding.
        if (viewer.AppliedRevision != viewer.Revision) return;
        viewer.Notice = "";
        var selection = viewer.Selection;
        if (buttonId == "sb_back" && selection.Selected != null) viewer.Selection = selection with { Selected = null };
        else if (buttonId == "sb_chat" && selection.Selected is int selected)
        {
            var entry = viewer.DrawnSnapshot?.Entries.FirstOrDefault(e => e.Endpoint.Index == selected);
            if (entry == null) return;
            var command = "connect " + entry.Endpoint.ConnectAddress;
            player.PrintToChat(" " + command);
            viewer.Notice = viewer.Runtime.Localization.Format("Hud.Sent", command);
        }
        else if (selection.Selected != null) return;
        else if (buttonId == "sb_refresh")
        {
            if (!viewer.Pending)
            {
                _confirmedUsers[player.Slot] = viewer.UserId;
                RenewTimeout(viewer);
                RequestSnapshot(viewer);
            }
            return;
        }
        else if (buttonId == "sb_clear" && selection.FreeOnly) viewer.Selection = selection with { FreeOnly = false, Page = 0 };
        else if (buttonId == "sb_free" && viewer.Snapshot != null) viewer.Selection = selection with { FreeOnly = !selection.FreeOnly, Page = 0 };
        else if (buttonId == "sb_prev") viewer.Selection = selection with { Page = Math.Max(0, selection.Page - 1) };
        else if (buttonId == "sb_next") viewer.Selection = selection with { Page = selection.Page + 1 };
        else if (buttonId.StartsWith("sb_sort_", StringComparison.Ordinal) && buttonId[8..] is "map" or "name" or "players")
        {
            var sort = buttonId[8..];
            viewer.Selection = selection with { Sort = sort, Ascending = selection.Sort == sort ? !selection.Ascending : sort != "players", Page = 0 };
        }
        else if (buttonId.StartsWith("sb_mode", StringComparison.Ordinal) && int.TryParse(buttonId[7..], out var tab) && viewer.DrawnSnapshot is { } drawn && tab >= 0 && tab < drawn.ModeOrder.Length)
            viewer.Selection = selection with { Mode = drawn.ModeOrder[tab], Page = 0 };
        else if (buttonId.StartsWith("sb_row", StringComparison.Ordinal) && int.TryParse(buttonId[6..], out var row) && row >= 0 && row < viewer.Rows.Length)
            viewer.Selection = selection with { Selected = viewer.Rows[row].Endpoint.Index };
        else return;
        _confirmedUsers[player.Slot] = viewer.UserId;
        RenewTimeout(viewer);
        Redraw(viewer);
    }

    private void RenewTimeout(HudViewer viewer)
    {
        if (viewer.Timeout is { } previous) { previous.Kill(); Timers.Remove(previous); }
        var opening = viewer.Opening;
        // The SDK exposes input capture on the server, but only a real button event confirms
        // this client received an interactive layout. Recover automatically on first use.
        var unconfirmed = !_confirmedUsers.TryGetValue(viewer.Slot, out var userId) || userId != viewer.UserId;
        viewer.Timeout = AddTimer(unconfirmed ? 10 : Config.HudTimeoutSeconds, () =>
        {
            if (!_viewers.TryGetValue(viewer.Slot, out var current) || current.Opening != opening) return;
            CloseHud(viewer.Slot);
            if (unconfirmed) QueueResponse(viewer.Slot, viewer.UserId);
        });
    }

    private void CloseHud(int slot)
    {
        if (!_viewers.Remove(slot, out var viewer)) return;
        viewer.Revision++;
        viewer.Query++;
        viewer.Worker?.Stop();
        if (viewer.Timeout is { } timer) { timer.Kill(); Timers.Remove(timer); }
        viewer.Timeout = null;
        var player = Utilities.GetPlayerFromSlot(slot);
        if (!Chat.ValidateCaller(player) || player!.UserId != viewer.UserId) return;
        try { viewer.View?.Hide(player); }
        catch (Exception ex) { Logger.LogWarning(ex, "Could not release Servers HUD for slot {Slot}", slot); }
    }

    private void ResetHud(bool destroySurface = true)
    {
        foreach (var slot in _viewers.Keys.ToArray()) CloseHud(slot);
        _confirmedUsers.Clear();
        _drawQueue.Clear();
        _drawQueued.Clear();
        _drawScheduled = false;
        _recoverScheduled = false;
        _hudGeneration++;
        if (destroySurface) _surface.Destroy();
    }

    private void ScheduleRecovery()
    {
        if (_recoverScheduled || _viewers.Count == 0) return;
        _recoverScheduled = true;
        var generation = _hudGeneration;
        Server.NextFrame(() =>
        {
            if (_hudGeneration != generation) return;
            _recoverScheduled = false;
            foreach (var viewer in _viewers.Values.ToArray())
            {
                if (Resolve(viewer) is not { } player) { CloseHud(viewer.Slot); continue; }
                if (viewer.View is { Valid: true }) continue;
                try
                {
                    if (!Attach(viewer, player)) { CloseHud(viewer.Slot); QueueResponse(viewer.Slot, viewer.UserId); continue; }
                    viewer.Drawing = null;
                    viewer.Writes = null;
                    Redraw(viewer);
                }
                catch (Exception ex) { ProjectionFailed(viewer.Slot, viewer.UserId, viewer.Opening, ex); }
            }
        });
    }
}

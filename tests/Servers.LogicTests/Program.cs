using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using Servers.Config;
using Servers.Services;
using Tomlyn;

var assertions = 0;
void Check(bool condition, string message)
{
    assertions++;
    if (!condition) throw new InvalidOperationException(message);
}
BrowserEndpoint Endpoint(int index, string mode = "", string name = "Same") => new(index, name, "127.0.0.1", "public.example", 27015, mode);
BrowserSnapshot Snapshot(int count) => BrowserModel.Snapshot(Enumerable.Range(0, count).Select(i => Endpoint(i)).ToArray(), Enumerable.Range(0, count).Select(i => new ServerQuery.QueryResult(true, "de_mirage", i, 32)).ToArray());

foreach (var count in new[] { 0, 1, 5, 6, 25 })
{
    var snap = Snapshot(count);
    var pages = Math.Max(1, (count + 4) / 5);
    var page = BrowserModel.Page(snap, new BrowserSelection(Page: 100));
    Check(page.Page == pages - 1 && page.Pages == pages, $"Page clamp {count}");
    Check(page.Entries.Length == (count == 0 ? 0 : count % 5 == 0 ? 5 : count % 5), $"Last page {count}");
    Check(BrowserModel.Page(snap, new BrowserSelection()).Entries.FirstOrDefault()?.Endpoint.Index == (count == 0 ? null : count - 1), $"Default online sort {count}");
}

var endpoints = new[] { Endpoint(0, "mirage"), Endpoint(1, "dm"), Endpoint(2), Endpoint(3, "awp"), Endpoint(4, "mirage") };
var results = new[]
{
    new ServerQuery.QueryResult(true, "workshop/123/de_mirage", 10, 10, 8),
    new ServerQuery.QueryResult(true, "custom-map", 3, 10, 9),
    new ServerQuery.QueryResult(),
    new ServerQuery.QueryResult(true, "de_dust2", 0, 0),
    new ServerQuery.QueryResult(true, "de_mirage", 0, 10)
};
var snapshot = BrowserModel.Snapshot(endpoints, results);
Check(snapshot.ModeTotals[0] == 2 && snapshot.ModeTotals[1] == 2 && snapshot.ModeTotals[8] == 0, "Human player totals and clamping");
Check(snapshot.Entries[0].Percent == 20 && snapshot.Entries[0].Tone == "Low" && !snapshot.Entries[0].Free, "Fill uses displayed players; availability uses physical occupancy");
Check(snapshot.ModeOrder.SequenceEqual(new[] { 0, 1, 2, 8, 9 }), "Old config and zero-player modes remain present");
var moreDm = (ServerQuery.QueryResult[])results.Clone();
moreDm[1] = new ServerQuery.QueryResult(true, "de_mirage", 31, 32);
var reordered = BrowserModel.Snapshot(endpoints, moreDm);
Check(reordered.ModeOrder.SequenceEqual(new[] { 0, 8, 1, 2, 9 }), "All pinned, other tabs by online descending, stable ties");
var free = BrowserModel.Page(snapshot, new BrowserSelection(FreeOnly: true));
Check(free.Entries.Select(e => e.Endpoint.Index).SequenceEqual(new[] { 1, 4 }), "Free uses physical players, excludes offline and unknown capacity");
Check(BrowserModel.Page(snapshot, new BrowserSelection(Mode: 1)).Entries.Length == 2, "Mode category independent of map");
foreach (var sort in new[] { "map", "name", "players" })
foreach (var ascending in new[] { true, false })
{
    var rows = BrowserModel.Page(snapshot, new BrowserSelection(Sort: sort, Ascending: ascending)).Entries;
    Check(rows[^1].Endpoint.Index == 2, "Offline last in every sort direction");
    if (sort == "name") Check(rows.Take(4).Select(e => e.Endpoint.Index).SequenceEqual(new[] { 0, 1, 3, 4 }), "Ties preserve configuration order");
}
foreach (var (percent, tone) in new[] { (40, "Low"), (41, "Mid"), (75, "Mid"), (76, "High") })
{
    var entry = new BrowserEntry(Endpoint(0), new ServerQuery.QueryResult(true, "map", percent, 100), percent);
    Check(entry.Percent == percent && entry.Tone == tone, $"Threshold {percent}");
}
Check(new BrowserEntry(Endpoint(0), new ServerQuery.QueryResult(true, "map", 255, 1), 255).Fill == "Pct100", "Overfull clipped");
var numeric = BrowserModel.Snapshot(new[] { Endpoint(0, name: "Server #10"), Endpoint(1, name: "Server #2") }, new[] { results[0], results[0] });
Check(BrowserModel.Page(numeric, new BrowserSelection(Sort: "name", Ascending: true)).Entries[0].Endpoint.Index == 1, "Server names use numeric collation");
Check(BrowserModel.MapClass("workshop/123/de_mirage") == "Map_de_mirage", "Workshop map allowlist");
Check(BrowserModel.MapFileName(@"workshop\123\Aim_MyMap_V2") == "Aim_MyMap_V2", "Map file preserves casing and underscores");
Check(BrowserModel.MapClass("de_mirage evil") == "", "Unknown image has neutral fallback");
Check(BrowserModel.PublicAddress("::1", 27015) == "[::1]:27015" && BrowserModel.PublicAddress("[::1]", 27015) == "[::1]:27015", "IPv6 alias brackets");
Check(BrowserModel.Clean("a\n\r\u0001b") == "ab", "Controls removed");

var layout = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "servers_browser.xml"));
var panels = layout.Descendants().Where(node => node.Attribute("id") != null)
    .ToDictionary(node => (string)node.Attribute("id")!, StringComparer.Ordinal);
var stylesheet = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "servers_browser.css"));
var styleClasses = Regex.Matches(stylesheet, @"\.([A-Za-z][A-Za-z0-9_]*)")
    .Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

foreach (var language in new[] { "en", "ru", "sk" })
{
    var loc = new Localization(Path.Combine(AppContext.BaseDirectory, "lang"), language);
    var refreshed = BrowserRenderer.Render(new BrowserRequest(0, reordered, new BrowserSelection(Mode: 1, FreeOnly: true), loc, false, ""));
    Check(refreshed.Classes[("sb_mode2", "Active")] && refreshed.Text["sb_mode_name1"] == loc["Hud.Mode.dm"] &&
          refreshed.Text["sb_mode_count2"] == "2" && refreshed.Rows.All(r => r.Endpoint.Mode == "mirage"), "Refresh keeps selected category and unfiltered badge total when tabs move");
    var loading = BrowserRenderer.Render(new BrowserRequest(1, null, new BrowserSelection(), loc, true, ""));
    Check(loading.Classes[("sb_empty", "Show")] && !loading.Classes[("sb_columns", "Show")], "Loading projection");
    Check(loading.Text.Values.All(v => !v.StartsWith("Hud.", StringComparison.Ordinal)), "Translation fallback " + language);
    Check(!loading.Classes[("sb_free", "Show")] && !loading.Classes[("sb_refresh", "Show")], "Loading shows only the exit action");
    var full = BrowserRenderer.Render(new BrowserRequest(2, snapshot, new BrowserSelection(Mode: 2, FreeOnly: true), loc, false, ""));
    Check(full.Classes[("sb_clear", "Show")] && full.Text["sb_free_text"] == loc["Hud.Free"], "Empty filtered mode has a clear action and keeps footer filter");
    var projection = BrowserRenderer.Render(new BrowserRequest(2, snapshot, new BrowserSelection(Selected: 0), loc, false, ""));
    Check(projection.Classes[("sb_detail", "Show")] && !projection.Classes[("sb_list", "Show")], "Details projection");
    Check(projection.Text["sb_connect"] == "connect public.example:27015", "Public alias distinct from query host");
    Check(projection.Text["sb_hero_map"] == "de_mirage", "Details use the A2S map name without a Workshop directory");
    Check(projection.Classes[("sb_hero", "Map_de_mirage")], "Details and row share map key");
    Check(projection.Text.Keys.All(id => panels.TryGetValue(id, out var panel) && (string?)panel.Attribute("text") == "{s:text}"), "Every projected text has a bound label");
    Check(projection.Classes.Keys.All(key => panels.ContainsKey(key.Panel) && styleClasses.Contains(key.Class)), "Every projected style has a layout panel and CSS rule");
    Check(!projection.Classes.ContainsKey(("sb_row0", "Show")) && !projection.Text.ContainsKey("sb_name0"), "Opening details skips hidden list projection");
    var list = BrowserRenderer.Render(new BrowserRequest(3, snapshot, new BrowserSelection(), loc, false, ""));
    Check(list.Text.Keys.All(id => panels.TryGetValue(id, out var panel) && (string?)panel.Attribute("text") == "{s:text}") &&
          list.Classes.Keys.All(key => panels.ContainsKey(key.Panel) && styleClasses.Contains(key.Class)), "List projection matches layout and stylesheet");
    var repeat = BrowserRenderer.Render(new BrowserRequest(3, snapshot, new BrowserSelection(Selected: 0), loc, false, ""));
    Check(projection.Text.OrderBy(k => k.Key).SequenceEqual(repeat.Text.OrderBy(k => k.Key)) && projection.Classes.OrderBy(k => k.Key).SequenceEqual(repeat.Classes.OrderBy(k => k.Key)), "Unchanged projection content is deterministic");
}
var localeRoot = Path.Combine(Path.GetTempPath(), "servers-locale-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(localeRoot);
try
{
    File.WriteAllText(Path.Combine(localeRoot, "legacy.json"), "{\"Servers.Header\":\"Header\",\"Servers.Line.Online\":\"Line\"}");
    Check(new Localization(localeRoot, "legacy", enableHud: false)["Servers.Header"] == "Header", "Chat-only installation works without HUD translations or English fallback");
    File.Copy(Path.Combine(AppContext.BaseDirectory, "lang/en.json"), Path.Combine(localeRoot, "en.json"));
    try { _ = new Localization(localeRoot, "missing"); Check(false, "Missing locale rejected"); }
    catch (FileNotFoundException) { Check(true, "Missing locale rejected"); }
    File.WriteAllText(Path.Combine(localeRoot, "custom.json"), "{\"Servers.Header\":\"Header\",\"Servers.Line.Online\":\"Line\"}");
    Check(new Localization(localeRoot, "custom")["Hud.Title"] == "Servers", "Old chat-only locale gains HUD fallback");
    File.WriteAllText(Path.Combine(localeRoot, "custom.json"), "{\"Servers.Header\":\"Header\"}");
    try { _ = new Localization(localeRoot, "custom"); Check(false, "Missing chat key rejected"); }
    catch (InvalidDataException) { Check(true, "Missing chat key rejected"); }
    foreach (var key in new[] { "Hud.FreeCount", "Hud.Sent" })
    {
        File.WriteAllText(Path.Combine(localeRoot, "custom.json"), "{\"Servers.Header\":\"Header\",\"Servers.Line.Online\":\"Line\",\"" + key + "\":\"broken {1}\"}");
        try { _ = new Localization(localeRoot, "custom"); Check(false, "Broken HUD format rejected"); }
        catch (FormatException) { Check(true, "Broken HUD format rejected"); }
    }
}
finally { Directory.Delete(localeRoot, recursive: true); }

// Read and write configurations with the same serializer settings as CounterStrikeSharp.
var jsonOptions = new JsonSerializerOptions { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip };
var tomlOptions = new TomlModelOptions { ConvertPropertyName = name => name };
var legacyJson = """
    {
      "CountBots": true,
      "Language": "ru",
      "Servers": [
        {"Name":"Public West","Address":"127.0.0.1","AliaseAdress":"west.example","Port":27023,"Mode":"mirage"},
        {"Name":"Public East","Address":"127.0.0.2","AliaseAdress":"east.example","Port":27024}
      ]
    }
    """;
var legacyToml = """
    CountBots = true
    Language = "ru"

    [[Servers]]
    Name = "Public West"
    Address = "127.0.0.1"
    AliaseAdress = "west.example"
    Port = 27023
    Mode = "mirage"

    [[Servers]]
    Name = "Public East"
    Address = "127.0.0.2"
    AliaseAdress = "east.example"
    Port = 27024
    """;
var expectedServers = new[]
{
    ("Public West", "127.0.0.1", "west.example", 27023, "mirage"),
    ("Public East", "127.0.0.2", "east.example", 27024, "")
};
void CheckServerConfig(PluginConfig config, string stage)
{
    Check(!config.CountBots && config.Language == "ru", $"{stage}: legacy config loads and disables bot counts");
    Check(config.Servers.Select(server => (server.Name, server.Address, server.AliaseAdress, server.Port, server.Mode))
        .SequenceEqual(expectedServers), $"{stage}: config contains exactly the saved servers in order");
}

var jsonConfig = JsonSerializer.Deserialize<PluginConfig>(legacyJson, jsonOptions)!;
CheckServerConfig(jsonConfig, "JSON first load");
var tomlConfig = Toml.ToModel<PluginConfig>(legacyToml, options: tomlOptions);
CheckServerConfig(tomlConfig, "TOML first load");

for (var round = 1; round <= 2; round++)
{
    var savedJson = JsonSerializer.SerializeToElement(jsonConfig, jsonOptions);
    Check(!savedJson.GetProperty("CountBots").GetBoolean(), "JSON saves CountBots as false");
    jsonConfig = savedJson.Deserialize<PluginConfig>(jsonOptions)!;
    CheckServerConfig(jsonConfig, $"JSON reload {round}");

    var savedToml = Toml.FromModel(tomlConfig, tomlOptions);
    Check(Toml.ToModel(savedToml)["CountBots"] is false, "TOML saves CountBots as false");
    tomlConfig = Toml.ToModel<PluginConfig>(savedToml, options: tomlOptions);
    CheckServerConfig(tomlConfig, $"TOML reload {round}");
}

var defaultPorts = new[] { 27015, 27016 };
Check(JsonSerializer.Deserialize<PluginConfig>("{}", jsonOptions)!.Servers.Select(server => server.Port).SequenceEqual(defaultPorts),
    "JSON without Servers keeps the example endpoints");
Check(Toml.ToModel<PluginConfig>("", options: tomlOptions).Servers.Select(server => server.Port).SequenceEqual(defaultPorts),
    "TOML without Servers keeps the example endpoints");
var emptyJsonConfig = JsonSerializer.Deserialize<PluginConfig>("""{"Servers":[]}""", jsonOptions)!;
Check(!emptyJsonConfig.Servers.Any() &&
    !JsonSerializer.SerializeToElement(emptyJsonConfig, jsonOptions).Deserialize<PluginConfig>(jsonOptions)!.Servers.Any(),
    "Explicitly empty JSON Servers stays empty after saving");
var emptyTomlConfig = Toml.ToModel<PluginConfig>("Servers = []", options: tomlOptions);
Check(!emptyTomlConfig.Servers.Any() &&
    !Toml.ToModel<PluginConfig>(Toml.FromModel(emptyTomlConfig, tomlOptions), options: tomlOptions).Servers.Any(),
    "Explicitly empty TOML Servers stays empty after saving");

// Test the real UDP transport, including the challenge exchange, shared in-flight request,
// positive TTL, zero TTL, timeouts, DNS failure and cancellation. The listener is loopback-only.
await using (var fixture = new A2sFixture())
{
    var query = new ServerQuery(400, 5);
    var tasks = Enumerable.Range(0, 25).Select(_ => query.QueryAsync("127.0.0.1", fixture.Port, CancellationToken.None)).ToArray();
    var answers = await Task.WhenAll(tasks);
    Check(answers.All(a => a.Ok && a.Map == "workshop/123/de_mirage" && a.Players == 13 && a.Bots == 3), "A2S fields");
    Check(fixture.Requests == 2, "One challenge exchange for 25 concurrent calls");
    await query.QueryAsync("127.0.0.1", fixture.Port, CancellationToken.None);
    Check(fixture.Requests == 2, "Fresh TTL emits zero UDP");
    var cold = new ServerQuery(400, 0);
    await cold.QueryAsync("127.0.0.1", fixture.Port, CancellationToken.None);
    await cold.QueryAsync("127.0.0.1", fixture.Port, CancellationToken.None);
    Check(fixture.Requests == 6, "Zero TTL re-queries sequential opens");
}
using (var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
{
    var port = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;
    Check(!(await new ServerQuery(200, 0).QueryAsync("127.0.0.1", port, CancellationToken.None)).Ok, "Silent endpoint times out");
    using var cancel = new CancellationTokenSource(30);
    try { await new ServerQuery(400, 0).QueryAsync("127.0.0.1", port, cancel.Token); Check(false, "Cancellation propagated"); }
    catch (OperationCanceledException) { Check(true, "Cancellation propagated"); }
}
Check(!(await new ServerQuery(200, 0).QueryAsync("invalid-host.invalid", 27015, CancellationToken.None)).Ok, "DNS failure becomes offline");

var english = new Localization(Path.Combine(AppContext.BaseDirectory, "lang"), "en");
await using (var botsOnly = new A2sFixture(players: 14, maxPlayers: 16, bots: 14))
await using (var mixed = new A2sFixture(players: 13, maxPlayers: 32, bots: 3))
await using (var humansOnly = new A2sFixture(players: 11, maxPlayers: 32, bots: 0))
{
    var udpEndpoints = new[]
    {
        Endpoint(0, "dm") with { Port = botsOnly.Port },
        Endpoint(1, "mirage") with { Port = mixed.Port },
        Endpoint(2, "mirage") with { Port = humansOnly.Port }
    };
    var query = new ServerQuery(400, 0);
    var udpResults = await Task.WhenAll(udpEndpoints.Select(e => query.QueryAsync(e.Address, e.Port, CancellationToken.None)));
    Check(udpResults.All(r => r.Ok) && udpResults.Select(r => r.HumanPlayers).SequenceEqual(new[] { 0, 10, 11 }),
        "Bot-only, mixed and human-only UDP results report human counts");
    var udpSnapshot = BrowserModel.Snapshot(udpEndpoints, udpResults);
    var list = BrowserRenderer.Render(new BrowserRequest(0, udpSnapshot, new BrowserSelection(), english, false, ""));
    Check(list.Rows.Select(r => r.Endpoint.Index).SequenceEqual(new[] { 2, 1, 0 }), "HUD sorts by humans");
    Check(list.Text["sb_count0"] == "11" && list.Text["sb_count1"] == "10" && list.Text["sb_count2"] == "0",
        "HUD rows show human counts");
    Check(list.Text["sb_mode_count0"] == "21" && list.Text["sb_mode_count1"] == "21" && list.Text["sb_mode_count2"] == "0",
        "HUD totals exclude bots");
    var detail = BrowserRenderer.Render(new BrowserRequest(1, udpSnapshot, new BrowserSelection(Selected: 0), english, false, ""));
    Check(detail.Text["sb_players_value"] == "0 / 16", "HUD details show zero humans for bots-only server");
    Check(detail.Text["sb_status_value"] == english.Format("Hud.FreeCount", 2), "HUD free slots use physical occupancy");
}

var completed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
var worker = new BrowserProjectionWorker(p => { if (p.Revision == 100) completed.TrySetResult(p.Revision); }, ex => completed.TrySetException(ex));
for (var i = 1; i <= 100; i++) worker.Queue(new BrowserRequest(i, Snapshot(25), new BrowserSelection(Page: i % 5), english, false, ""));
Check(await completed.Task.WaitAsync(TimeSpan.FromSeconds(5)) == 100, "Coalesced worker eventually delivers latest event");
Console.WriteLine($"PASS: {assertions} assertions; real loopback UDP fixtures stopped.");

sealed class A2sFixture : IAsyncDisposable
{
    private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private int _requests;
    private readonly byte[] _info;
    public int Requests => Volatile.Read(ref _requests);
    public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
    public A2sFixture(byte players = 13, byte maxPlayers = 32, byte bots = 3)
    {
        _info = [255, 255, 255, 255, 0x49, 17,
            .. Encoding.UTF8.GetBytes("Fixture\0workshop/123/de_mirage\0csgo\0Counter-Strike 2\0"),
            0, 0, players, maxPlayers, bots];
        _loop = Run();
    }
    private async Task Run()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var request = await _udp.ReceiveAsync(_stop.Token);
                Interlocked.Increment(ref _requests);
                await Task.Delay(10, _stop.Token);
                byte[] answer = request.Buffer.Length < 29
                    ? [255, 255, 255, 255, 0x41, 1, 2, 3, 4]
                    : _info;
                await _udp.SendAsync(answer, request.RemoteEndPoint, _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _loop;
        _udp.Dispose();
        _stop.Dispose();
    }
}

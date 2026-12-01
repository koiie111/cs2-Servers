using System.Globalization;
using System.Net;

namespace Servers.Services;

internal sealed record BrowserEndpoint(int Index, string Name, string Address, string AliaseAdress, int Port, string Mode)
{
    internal string ConnectAddress => BrowserModel.PublicAddress(string.IsNullOrWhiteSpace(AliaseAdress) ? Address : AliaseAdress, Port);
}

internal sealed record BrowserEntry(BrowserEndpoint Endpoint, ServerQuery.QueryResult Result, int ShownPlayers)
{
    internal bool Free => Result.Ok && Result.MaxPlayers > 0 && Result.Players < Result.MaxPlayers;
    internal int Percent => Result.MaxPlayers > 0 ? Math.Clamp((int)Math.Round(100d * ShownPlayers / Result.MaxPlayers, MidpointRounding.AwayFromZero), 0, 100) : 0;
    internal string Fill => "Pct" + (5 * (int)Math.Round(Percent / 5d, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
    internal string Tone => Percent <= 40 ? "Low" : Percent <= 75 ? "Mid" : "High";
}

internal sealed record BrowserSnapshot(BrowserEntry[] Entries, int[] ModeTotals, bool[] Modes);
internal sealed record BrowserSelection(int Mode = 0, bool FreeOnly = false, string Sort = "players", bool Ascending = false, int Page = 0, int? Selected = null);
internal sealed record BrowserPage(BrowserEntry[] Entries, int Page, int Pages);

internal static class BrowserModel
{
    private static readonly CompareInfo SortText = CultureInfo.InvariantCulture.CompareInfo;
    internal static readonly string[] Modes = ["all", "mirage", "awp", "sandstone", "dust2", "aim", "retake", "bhop", "dm", "other"];
    internal static readonly HashSet<string> Maps = new(StringComparer.Ordinal)
    {
        "de_ancient", "de_anubis", "de_dust2", "de_inferno", "de_mirage", "de_nuke", "de_overpass",
        "de_mirage_fps", "de_mirage_christmas", "de_dust2_christmas", "awp_lego_2_4ill", "awp_lego_2_winter",
        "bhop_emevaelx3", "aim_redline", "sandstone_new"
    };

    internal static string Clean(string? value) => string.Concat((value ?? "").Where(c => !char.IsControl(c) && c is not '\u2028' and not '\u2029'));
    internal static string PublicAddress(string host, int port)
    {
        host = Clean(host).Trim();
        if (host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
        return IPAddress.TryParse(host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{host}]:{port}" : $"{host}:{port}";
    }
    internal static int Mode(string? mode)
    {
        var index = Array.IndexOf(Modes, (mode ?? "").Trim().ToLowerInvariant());
        return index > 0 ? index : 9;
    }
    internal static string MapKey(string? map) => Clean(map).Replace('\\', '/').Split('/').Last().ToLowerInvariant();
    internal static string MapClass(string? map) => Maps.Contains(MapKey(map)) ? "Map_" + MapKey(map) : "";
    internal static string MapName(string? map) => MapKey(map) switch
    {
        "de_ancient" => "Ancient", "de_anubis" => "Anubis", "de_dust2" => "Dust2", "de_inferno" => "Inferno",
        "de_mirage" => "Mirage", "de_nuke" => "Nuke", "de_overpass" => "Overpass", "de_mirage_fps" => "Mirage FPS",
        "de_mirage_christmas" => "Mirage Christmas", "de_dust2_christmas" => "Dust2 Christmas", "awp_lego_2_4ill" => "AWP Lego 2 · 4ill",
        "awp_lego_2_winter" => "AWP Lego 2 Winter", "bhop_emevaelx3" => "Bhop Emevaelx3", "aim_redline" => "Aim Redline", "sandstone_new" => "Sandstone",
        _ => Clean(map)
    };
    internal static BrowserSnapshot Snapshot(BrowserEndpoint[] endpoints, ServerQuery.QueryResult[] results, bool countBots)
    {
        var entries = new BrowserEntry[endpoints.Length];
        var totals = new int[10];
        var modes = new bool[10];
        modes[0] = true;
        for (var i = 0; i < entries.Length; i++)
        {
            var result = results[i];
            var shown = result.Ok ? countBots ? result.Players : Math.Max(0, result.Players - result.Bots) : 0;
            entries[i] = new BrowserEntry(endpoints[i], result, shown);
            var mode = Mode(endpoints[i].Mode);
            totals[0] += shown;
            totals[mode] += shown;
            modes[mode] = true;
        }
        return new BrowserSnapshot(entries, totals, modes);
    }
    internal static BrowserPage Page(BrowserSnapshot snapshot, BrowserSelection selection)
    {
        var entries = snapshot.Entries.Where(e => (selection.Mode == 0 || Mode(e.Endpoint.Mode) == selection.Mode) && (!selection.FreeOnly || e.Free)).ToArray();
        Array.Sort(entries, (a, b) =>
        {
            if (a.Result.Ok != b.Result.Ok) return a.Result.Ok ? -1 : 1;
            // Offline entries always retain configuration order, independently of direction.
            var cmp = !a.Result.Ok ? 0 : selection.Sort switch
            {
                "name" => SortText.Compare(a.Endpoint.Name, b.Endpoint.Name, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering),
                "map" => SortText.Compare(MapName(a.Result.Map), MapName(b.Result.Map), CompareOptions.IgnoreCase | CompareOptions.NumericOrdering),
                _ => a.ShownPlayers.CompareTo(b.ShownPlayers)
            };
            return (selection.Ascending ? cmp : -cmp) is var order && order != 0 ? order : a.Endpoint.Index.CompareTo(b.Endpoint.Index);
        });
        var pages = Math.Max(1, (entries.Length + 4) / 5);
        var page = Math.Clamp(selection.Page, 0, pages - 1);
        return new BrowserPage(entries.Skip(page * 5).Take(5).ToArray(), page, pages);
    }
}

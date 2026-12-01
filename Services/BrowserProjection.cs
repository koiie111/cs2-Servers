namespace Servers.Services;

// These types contain only managed values. Building, sorting and formatting never touches the game API.
internal sealed record BrowserRequest(long Revision, BrowserSnapshot? Snapshot, BrowserSelection Selection, Localization Text, bool Pending, string Notice);
internal sealed record BrowserProjection(long Revision, BrowserSelection Selection, Dictionary<string, string> Text, Dictionary<(string Panel, string Class), bool> Classes, BrowserEntry[] Rows);

internal static class BrowserRenderer
{
    internal static BrowserProjection Render(BrowserRequest request)
    {
        var text = new Dictionary<string, string>(StringComparer.Ordinal);
        var classes = new Dictionary<(string, string), bool>();
        void T(string id, string value) => text[id] = BrowserModel.Clean(value);
        void C(string id, string name, bool enabled) => classes[(id, name)] = enabled;
        void L(string id, string key) => T(id, request.Text["Hud." + key]);
        void Variant(string id, IEnumerable<string> values, string selected)
        { foreach (var value in values) C(id, value, value == selected); }
        var snapshot = request.Snapshot;
        var selection = request.Selection;
        var page = snapshot == null ? new BrowserPage([], 0, 1) : BrowserModel.Page(snapshot, selection);
        selection = selection with { Page = page.Page };
        var detail = snapshot?.Entries.FirstOrDefault(e => e.Endpoint.Index == selection.Selected);
        if (selection.Selected != null && detail == null) selection = selection with { Selected = null };
        var inDetail = detail != null;
        C("sb_list", "Show", !inDetail);
        C("sb_detail", "Show", inDetail);
        C("sb_tabs", "Show", !inDetail && snapshot != null);
        C("sb_extra_tabs", "Show", !inDetail && snapshot?.Modes[9] == true);
        C("sb_columns", "Show", !inDetail && page.Entries.Length > 0);
        C("sb_empty", "Show", !inDetail && page.Entries.Length == 0);
        C("sb_pager", "Show", !inDetail && page.Pages > 1);
        C("sb_prev", "Muted", page.Page == 0);
        C("sb_next", "Muted", page.Page + 1 >= page.Pages);
        C("sb_free", "Active", selection.FreeOnly);
        C("sb_refresh", "Muted", request.Pending);
        C("sb_refresh", "Active", request.Pending);
        C("sb_notice", "Show", request.Notice.Length > 0);
        T("sb_notice", request.Notice);
        T("sb_page", $"{page.Page + 1} / {page.Pages}");
        L("sb_empty_text", snapshot == null ? "Loading" : snapshot.Entries.Length == 0 ? "Empty" : selection.FreeOnly ? "NoFree" : "EmptyMode");
        L("sb_title", "Title");
        L("sb_free_text", selection.FreeOnly && page.Entries.Length == 0 ? "ClearFree" : "Free");
        L("sb_refresh_text", request.Pending ? "Refreshing" : "Refresh");
        L("sb_play_text", "Play");
        L("sb_back_text", "Back");
        L("sb_chat_text", "Chat");
        L("sb_hero_caption", "Map");
        L("sb_players_label", "Players");
        L("sb_status_label", "Status");
        L("sb_connect_hint", "ConnectHint");
        foreach (var key in new[] { "map", "name", "players" })
        {
            var current = selection.Sort == key;
            T($"sb_sort_{key}_text", request.Text["Hud.Sort." + key] + (current ? selection.Ascending ? " ↑" : " ↓" : ""));
            C($"sb_sort_{key}", "Active", current);
        }
        for (var i = 0; i < 10; i++)
        {
            C($"sb_mode{i}", "Show", snapshot?.Modes[i] == true);
            C($"sb_mode{i}", "Active", selection.Mode == i);
            L($"sb_mode_name{i}", "Mode." + BrowserModel.Modes[i]);
            T($"sb_mode_count{i}", (snapshot?.ModeTotals[i] ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        for (var i = 0; i < 5; i++)
        {
            var entry = i < page.Entries.Length ? page.Entries[i] : null;
            C($"sb_row{i}", "Show", !inDetail && entry != null);
            if (entry == null) continue;
            var ok = entry.Result.Ok;
            T($"sb_name{i}", entry.Endpoint.Name);
            T($"sb_map{i}", ok ? BrowserModel.MapName(entry.Result.Map) + (entry.Result.MaxPlayers > 0 && !entry.Free ? " · " + request.Text["Hud.Full"] : "") : request.Text["Hud.UnknownMap"]);
            T($"sb_count{i}", ok ? $"{entry.ShownPlayers} / {(entry.Result.MaxPlayers > 0 ? entry.Result.MaxPlayers.ToString() : "—")}" : request.Text["Hud.NoResponse"]);
            Variant($"sb_thumb{i}", BrowserModel.Maps.Select(m => "Map_" + m), ok ? BrowserModel.MapClass(entry.Result.Map) : "");
            C($"sb_track{i}", "Show", ok && entry.Result.MaxPlayers > 0);
            Variant($"sb_fill{i}", Enumerable.Range(0, 21).Select(n => "Pct" + n * 5), entry.Fill);
            Variant($"sb_fill{i}", new[] { "Low", "Mid", "High" }, entry.Tone);
        }
        if (detail != null)
        {
            T("sb_title", detail.Endpoint.Name);
            T("sb_hero_map", detail.Result.Ok ? BrowserModel.MapName(detail.Result.Map) : request.Text["Hud.UnknownMap"]);
            Variant("sb_hero", BrowserModel.Maps.Select(m => "Map_" + m), detail.Result.Ok ? BrowserModel.MapClass(detail.Result.Map) : "");
            T("sb_players_value", detail.Result.Ok ? $"{detail.ShownPlayers} / {(detail.Result.MaxPlayers > 0 ? detail.Result.MaxPlayers.ToString() : "—")}" : "—");
            T("sb_status_value", !detail.Result.Ok ? request.Text["Hud.NoResponse"] : detail.Result.MaxPlayers < 1 ? request.Text["Hud.UnknownCapacity"] : !detail.Free ? request.Text["Hud.Full"] : request.Text.Format("Hud.FreeCount", detail.Result.MaxPlayers - detail.Result.Players));
            T("sb_connect", "connect " + detail.Endpoint.ConnectAddress);
        }
        return new BrowserProjection(request.Revision, selection, text, classes, page.Entries);
    }
}

// At most one worker and one replaceable waiting request per viewer, including during click bursts.
internal sealed class BrowserProjectionWorker(Action<BrowserProjection> deliver, Action<Exception> failed)
{
    private readonly object _gate = new();
    private BrowserRequest? _latest;
    private bool _running;
    private bool _stopped;
    internal void Stop()
    {
        lock (_gate) { _stopped = true; _latest = null; }
    }
    internal void Queue(BrowserRequest request)
    {
        lock (_gate)
        {
            if (_stopped) return;
            _latest = request;
            if (_running) return;
            _running = true;
        }
        _ = Task.Run(Run);
    }
    private void Run()
    {
        while (true)
        {
            BrowserRequest request;
            lock (_gate)
            {
                if (_stopped || _latest == null) { _running = false; return; }
                request = _latest;
                _latest = null;
            }
            try
            {
                var projection = BrowserRenderer.Render(request);
                lock (_gate) { if (_stopped) continue; }
                deliver(projection);
            }
            catch (Exception ex) { failed(ex); }
        }
    }
}

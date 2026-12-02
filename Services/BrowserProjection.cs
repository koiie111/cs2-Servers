namespace Servers.Services;

// These types contain only managed values. Building, sorting and formatting never touches the game API.
internal sealed record BrowserRequest(long Revision, BrowserSnapshot? Snapshot, BrowserSelection Selection, Localization Text, bool Pending, string Notice);
internal sealed record BrowserProjection(long Revision, BrowserSelection Selection, Dictionary<string, string> Text, Dictionary<(string Panel, string Class), bool> Classes, BrowserEntry[] Rows);

internal static class BrowserRenderer
{
    private static readonly string[] MapClasses = BrowserModel.Maps.Select(map => "Map_" + map).ToArray();
    private static readonly string[] FillClasses = Enumerable.Range(0, 21).Select(step => "Pct" + step * 5).ToArray();
    private static readonly string[] Tones = ["Low", "Mid", "High"];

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
        var detail = selection.Selected is int selected
            ? snapshot?.Entries.FirstOrDefault(e => e.Endpoint.Index == selected)
            : null;
        C("sb_list", "Show", detail == null);
        C("sb_detail", "Show", detail != null);
        var noticeId = detail == null ? "sb_notice" : "sb_detail_notice";
        C(noticeId, "Show", request.Notice.Length > 0);
        T(noticeId, request.Notice);
        if (detail != null)
        {
            L("sb_back_text", "Back");
            L("sb_chat_text", "Chat");
            L("sb_hero_caption", "Map");
            L("sb_players_label", "Players");
            L("sb_status_label", "Status");
            L("sb_connect_hint", "ConnectHint");
            T("sb_title", detail.Endpoint.Name);
            var mapFile = detail.Result.Ok ? BrowserModel.MapFileName(detail.Result.Map) : "";
            T("sb_hero_map", mapFile.Length > 0 ? mapFile : request.Text["Hud.UnknownMap"]);
            Variant("sb_hero", MapClasses, detail.Result.Ok ? BrowserModel.MapClass(detail.Result.Map) : "");
            T("sb_players_value", detail.Result.Ok ? $"{detail.ShownPlayers} / {(detail.Result.MaxPlayers > 0 ? detail.Result.MaxPlayers.ToString() : "—")}" : "—");
            T("sb_status_value", !detail.Result.Ok ? request.Text["Hud.NoResponse"] : detail.Result.MaxPlayers < 1 ? request.Text["Hud.UnknownCapacity"] : !detail.Free ? request.Text["Hud.Full"] : request.Text.Format("Hud.FreeCount", detail.Result.MaxPlayers - detail.Result.Players));
            T("sb_connect", "connect " + detail.Endpoint.ConnectAddress);
            return new BrowserProjection(request.Revision, selection, text, classes, []);
        }
        var page = snapshot == null ? new BrowserPage([], 0, 1) : BrowserModel.Page(snapshot, selection);
        selection = selection with { Page = page.Page, Selected = null };
        C("sb_tabs", "Show", snapshot != null);
        C("sb_extra_tabs", "Show", snapshot?.ModeOrder.Length > 9);
        C("sb_columns", "Show", page.Entries.Length > 0);
        C("sb_empty", "Show", page.Entries.Length == 0);
        C("sb_pager", "Show", page.Pages > 1);
        C("sb_prev", "Muted", page.Page == 0);
        C("sb_next", "Muted", page.Page + 1 >= page.Pages);
        C("sb_free", "Show", snapshot != null);
        C("sb_refresh", "Show", snapshot != null);
        C("sb_clear", "Show", selection.FreeOnly && snapshot?.Entries.Length > 0 && page.Entries.Length == 0);
        C("sb_free", "Active", selection.FreeOnly);
        C("sb_refresh", "Muted", request.Pending);
        C("sb_refresh", "Active", request.Pending);
        T("sb_page", $"{page.Page + 1} / {page.Pages}");
        L("sb_empty_text", snapshot == null ? "Loading" : snapshot.Entries.Length == 0 ? "Empty" : selection.FreeOnly ? "NoFree" : "EmptyMode");
        L("sb_title", "Title");
        L("sb_free_text", "Free");
        L("sb_clear_text", "ClearFree");
        L("sb_refresh_text", request.Pending ? "Refreshing" : "Refresh");
        L("sb_play_text", "Play");
        foreach (var key in new[] { "map", "name", "players" })
        {
            var current = selection.Sort == key;
            T($"sb_sort_{key}_text", request.Text["Hud.Sort." + key] + (current ? selection.Ascending ? " ↑" : " ↓" : ""));
            C($"sb_sort_{key}", "Active", current);
        }
        for (var i = 0; i < 10; i++)
        {
            var visible = snapshot != null && i < snapshot.ModeOrder.Length;
            C($"sb_mode{i}", "Show", visible);
            if (!visible) continue;
            var mode = snapshot!.ModeOrder[i];
            C($"sb_mode{i}", "Active", selection.Mode == mode);
            C($"sb_mode{i}", "LongTab", mode == 3);
            C($"sb_mode{i}", "ShortTab", mode is 0 or 5 or 8);
            L($"sb_mode_name{i}", "Mode." + BrowserModel.Modes[mode]);
            T($"sb_mode_count{i}", snapshot.ModeTotals[mode].ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        for (var i = 0; i < 5; i++)
        {
            var entry = i < page.Entries.Length ? page.Entries[i] : null;
            C($"sb_row{i}", "Show", entry != null);
            if (entry == null) continue;
            var ok = entry.Result.Ok;
            T($"sb_name{i}", entry.Endpoint.Name);
            T($"sb_map{i}", ok ? BrowserModel.MapName(entry.Result.Map) + (entry.Result.MaxPlayers > 0 && !entry.Free ? " · " + request.Text["Hud.FullShort"] : "") : request.Text["Hud.UnknownMap"]);
            T($"sb_count{i}", ok ? entry.ShownPlayers.ToString() : request.Text["Hud.NoResponse"]);
            T($"sb_capacity{i}", ok ? "/ " + (entry.Result.MaxPlayers > 0 ? entry.Result.MaxPlayers.ToString() : "—") : "");
            C($"sb_count{i}", "Offline", !ok);
            var mapClass = ok ? BrowserModel.MapClass(entry.Result.Map) : "";
            Variant($"sb_thumb{i}", MapClasses, mapClass);
            C($"sb_placeholder{i}", "Show", mapClass.Length == 0);
            C($"sb_track{i}", "Show", ok && entry.Result.MaxPlayers > 0);
            Variant($"sb_fill{i}", FillClasses, entry.Fill);
            Variant($"sb_fill{i}", Tones, entry.Tone);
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

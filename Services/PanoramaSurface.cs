using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;

namespace Servers.Services;

internal sealed class PanoramaSurface
{
    private CCSCustomHudLayout? _entity;
    private uint _handle;
    private MemoryFunctionWithReturn<string, int, IntPtr>? _create;
    private MemoryFunctionVoid<IntPtr>? _remove;
    private readonly Dictionary<int, View> _slots = [];
    internal bool Ready => _entity is { IsValid: true };
    internal bool Owns(CCSCustomHudLayout entity) => Ready && entity.Handle == _entity!.Handle;
    internal bool Matches(CEntityInstance entity) => _handle != 0 && entity.EntityHandle.Raw == _handle;
    internal bool NativeReady => _create != null && _remove != null;
    internal void PrepareNativeFunctions()
    {
        if (NativeReady) return;
        // These are the SDK's own two signatures and wrappers. Referencing VirtualFunctions
        // initializes its entire unrelated function table and scans dozens of signatures.
        // Resolve just what this surface needs once, during plugin Load/config activation.
        var create = new MemoryFunctionWithReturn<string, int, IntPtr>(GameData.GetSignature("UTIL_CreateEntityByName"));
        var remove = new MemoryFunctionVoid<IntPtr>(GameData.GetSignature("UTIL_Remove"));
        if (create.Handle == IntPtr.Zero || remove.Handle == IntPtr.Zero) throw new InvalidOperationException("CSS could not resolve the HUD entity functions.");
        _create = create;
        _remove = remove;
    }
    internal bool Ensure()
    {
        if (Ready) return true;
        _slots.Clear();
        PrepareNativeFunctions();
        var handle = _create!.Invoke("custom_hud_layout", -1);
        if (handle == IntPtr.Zero) return false;
        var entity = new CCSCustomHudLayout(handle);
        try
        {
            using var keys = new CEntityKeyValues();
            keys.SetString("layout", "panorama/layout/custom_game/servers_browser.vxml_c");
            keys.SetBool("observable", false);
            keys.SetVector("origin", 0, 0, 0);
            entity.DispatchSpawn(keys);
            _entity = entity;
            _handle = entity.EntityHandle.Raw;
            return entity.IsValid;
        }
        catch
        {
            if (entity.IsValid) _remove!.Invoke(handle);
            throw;
        }
    }
    internal View? For(CCSPlayerController player)
    {
        if (!Ready || player.Slot < 0 || player.Slot >= _entity!.PlayerLayoutStates.Count) return null;
        // Native layout state is indexed by slot. Keep its diff cache across disconnects so a new
        // occupant also clears classes left by the previous occupant before revealing the root.
        if (!_slots.TryGetValue(player.Slot, out var view)) _slots[player.Slot] = view = new View(_entity);
        return view;
    }
    internal void Forget()
    {
        _entity = null;
        _handle = 0;
        _slots.Clear();
    }
    internal void Destroy()
    {
        var entity = _entity;
        Forget();
        if (entity is { IsValid: true }) _remove!.Invoke(entity.Handle);
    }
    internal sealed record Write(string Panel, string Key, string? Text = null, bool Enabled = false);
    internal sealed class View(CCSCustomHudLayout entity)
    {
        private readonly Dictionary<string, string> _text = new(StringComparer.Ordinal);
        private readonly HashSet<(string, string)> _classes = [];
        internal bool Valid => entity.IsValid;
        internal bool Captures(CCSPlayerController player) => Valid && player.IsValid && entity.IsInputCaptureEnabled(player);
        internal bool Capture(CCSPlayerController player, bool enabled)
        {
            if (!Valid || !player.IsValid) return false;
            if (Captures(player) != enabled) entity.SetInputCaptureEnabled(player, enabled);
            return Captures(player) == enabled;
        }
        internal void Hide(CCSPlayerController player)
        {
            if (Valid && player.IsValid)
            {
                try { Apply(player, new Write("sb_root", "Show", Enabled: false)); }
                finally { Capture(player, false); }
            }
        }
        internal Queue<Write> Diff(BrowserProjection projection)
        {
            var writes = new Queue<Write>();
            foreach (var (id, value) in projection.Text)
                if (!_text.TryGetValue(id, out var previous) || previous != value) writes.Enqueue(new Write(id, "text", value));
            // The write budget can split a screen change over multiple frames. Finish its
            // labels and image classes before revealing the new screen.
            foreach (var (key, enabled) in projection.Classes)
            {
                if (key.Panel is "sb_list" or "sb_detail") continue;
                if (_classes.Contains(key) != enabled) writes.Enqueue(new Write(key.Panel, key.Class, Enabled: enabled));
            }
            var detail = projection.Classes[("sb_detail", "Show")];
            QueueVisibility(detail ? "sb_list" : "sb_detail", false);
            QueueVisibility(detail ? "sb_detail" : "sb_list", true);

            void QueueVisibility(string panel, bool show)
            {
                if (_classes.Contains((panel, "Show")) != show) writes.Enqueue(new Write(panel, "Show", Enabled: show));
            }
            if (!_classes.Contains(("sb_root", "Show"))) writes.Enqueue(new Write("sb_root", "Show", Enabled: true));
            return writes;
        }
        internal void Apply(CCSPlayerController player, Write write)
        {
            if (write.Text != null)
            {
                if (_text.TryGetValue(write.Panel, out var previous) && previous == write.Text) return;
                entity.SetDialogVariableStringForPlayer(player, write.Panel, "text", write.Text);
                _text[write.Panel] = write.Text;
            }
            else if (_classes.Contains((write.Panel, write.Key)) != write.Enabled)
            {
                entity.SetHasClassForPlayer(player, write.Panel, write.Key, write.Enabled);
                if (write.Enabled) _classes.Add((write.Panel, write.Key));
                else _classes.Remove((write.Panel, write.Key));
            }
        }
    }
}

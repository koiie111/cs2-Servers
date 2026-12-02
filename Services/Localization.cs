using System.Text.Json;

namespace Servers.Services;

public class Localization
{
    private readonly Dictionary<string, string> _strings = new(StringComparer.OrdinalIgnoreCase);

    public Localization(string langDirectory, string defaultLanguage = "en", bool enableHud = true)
    {
        // Keep the existing chat contract: a missing locale or mandatory chat translation rejects
        // reload. Only the newly added HUD keys may fall back to the bundled English strings.
        var language = Path.GetFileName(defaultLanguage);
        var file = Path.Combine(langDirectory, $"{language}.json");
        Load(file);
        foreach (var key in new[] { "Servers.Header", "Servers.Line.Online" })
        {
            if (!_strings.TryGetValue(key, out var value) || value is null)
                throw new InvalidDataException($"Missing translation '{key}' in '{file}'.");
        }
        if (!enableHud) return;
        var fallback = Path.Combine(langDirectory, "en.json");
        if (!string.Equals(file, fallback, StringComparison.OrdinalIgnoreCase))
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(fallback)) ?? new();
            foreach (var (key, value) in data)
                if (key.StartsWith("Hud.", StringComparison.Ordinal) && !_strings.ContainsKey(key)) _strings[key] = value;
        }
        foreach (var key in new[] { "Hud.FreeCount", "Hud.Sent" })
            if (!_strings.ContainsKey(key)) throw new InvalidDataException($"Missing translation '{key}' in '{fallback}'.");
        _ = Format("Hud.FreeCount", 1);
        _ = Format("Hud.Sent", "connect example:27015");
    }

    private void Load(string file)
    {
        var json = File.ReadAllText(file);
        var data = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        foreach (var kv in data)
            _strings[kv.Key] = kv.Value;
    }

    public string this[string key] => _strings.TryGetValue(key, out var v) ? v : key;
    public string Format(string key, params object[] args) => string.Format(System.Globalization.CultureInfo.InvariantCulture, this[key], args);
}

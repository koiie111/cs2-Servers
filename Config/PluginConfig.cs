using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API.Core;

namespace Servers.Config;

public class PluginConfig : BasePluginConfig
{
    [JsonPropertyName("Language")] public string Language { get; set; } = "en";
    [JsonPropertyName("ChatPrefix")] public string ChatPrefix { get; set; } = " {green}[!servers]{default}";
    [JsonPropertyName("CommandNames")] public string[] CommandNames { get; set; } = new[] { "servers" };
    [JsonPropertyName("QueryTimeoutMs")] public int QueryTimeoutMs { get; set; } = 900;
    [JsonPropertyName("CacheTtlSeconds")] public int CacheTtlSeconds { get; set; } = 5;
    [JsonPropertyName("AdvertIntervalSeconds")] public int AdvertIntervalSeconds { get; set; } = 120;
    
    // Keep the legacy key readable by both JSON and TOML. Online counts always exclude bots.
    [JsonPropertyName("CountBots")] public bool CountBots { get => false; set { } }
    [JsonPropertyName("EnablePanoramaHud")] public bool EnablePanoramaHud { get; set; } = false;
    [JsonPropertyName("HudTimeoutSeconds")] public int HudTimeoutSeconds { get; set; } = 60;

    [JsonPropertyName("Servers")] public Collection<ServerEndpoint> Servers { get; set; } = new ExampleServerEndpoints();

    // Tomlyn appends [[Servers]] to the existing collection. Replace the examples on the first insert.
    private sealed class ExampleServerEndpoints() : Collection<ServerEndpoint>(
        [
            new() { Name = "Public #1", Address = "127.0.0.1", AliaseAdress = "127.0.0.1", Port = 27015 },
            new() { Name = "Public #2", Address = "127.0.0.1", AliaseAdress = "127.0.0.1", Port = 27016 }
        ])
    {
        private bool _hasExamples = true;

        protected override void InsertItem(int index, ServerEndpoint item)
        {
            if (_hasExamples)
            {
                _hasExamples = false;
                base.ClearItems();
                index = 0;
            }

            base.InsertItem(index, item);
        }
    }
}

public class ServerEndpoint
{
    public string Name { get; set; } = "Server";
    public string Address { get; set; } = "127.0.0.1";
    public string AliaseAdress { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 27015;
    public string Mode { get; set; } = "";
}

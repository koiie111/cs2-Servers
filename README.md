<h1 align="center">
  CS2 Servers
</h1>

<p align="center">
<i>Loved the tool? Please consider <a href="https://paypal.com/paypalme/playpointsk">donating</a> 💸 to help it improve!</i>
</p>

<p align="center">
<a href="https://www.paypal.com/paypalme/playpointsk"><img src="https://img.shields.io/badge/support-PayPal-blue?logo=PayPal&style=flat-square&label=Donate"/>
</a>
</p>

---

## 📜 About the Plugin

A **Counter-Strike 2 plugin** for **CounterStrikeSharp** that shows the status of your reachable servers (map, players, slots, and connection address).
Useful for communities with multiple servers.

<p align="center">
  <img src="https://i.ibb.co/Z654ycY9/servers.png" alt="Servers Plugin Preview"/>
</p>

The plugin supports:
- **Configurable command names** (`servers`, etc.)
- **Configurable chat prefix and language**
- **Configurable query timeout & cache TTL**
- **Language files** for English, Russian and Slovak
- **Optional Panorama browser** with mode totals, available slots, sorting, pagination, map images and private connection details
- **Safe multithreading** – queries are offloaded, chat runs on main thread
- **Automatic broadcast** – every X seconds (configurable), a random online server is advertised in chat
- **Human player counts** in the server browser, chat list and automatic broadcasts

---

## 🔹 Commands

1. **`servers`** – *Show servers list*
    - Opens the Panorama browser when enabled. The default chat list displays reachable servers in configuration order.
2. **`servers_reload_config`** (`@css/root`) – Reloads settings and restarts the broadcast timer. Command aliases are registered when the plugin loads.
3. **`servers_reset_config`** (`@css/root`) – Writes the active configuration to disk and restarts the broadcast timer.
4. **`servers_chat`** – Closes the browser and sends the chat list to the caller.
5. **`servers_close`** – Closes the browser and releases its input capture.

---

## 🛠 Installation

**Requirements**
- CounterStrikeSharp 1.0.380 with its .NET 10 runtime. Building from source requires the .NET 10 SDK.

**Steps**
1. Build the plugin (`dotnet build -c Release`) or download prebuilt.
2. Copy the DLL and `lang/` folder to:
   ```
   /game/csgo/addons/counterstrikesharp/plugins/Servers/
   ```
3. Start or restart the server.

### Enable the Panorama browser

The compiled resources are in [addon/servers_browser/pak01.vpk](addon/servers_browser/pak01.vpk) in the repository and `client/servers_browser/pak01.vpk` in the downloadable build. Merge its `panorama/` directory into the addon you already distribute for other HUDs, preserving the internal paths. For a private LAN test you can extract that directory with VPKEdit and mount the extracted content on both the server and client. Verify opening, clicking a row and closing on a client that received the addon before enabling the HUD for players.

Set `EnablePanoramaHud` to `true` in the active Servers configuration and reload with `servers_reload_config`. Each endpoint can specify `Mode` as `mirage`, `awp`, `sandstone`, `dust2`, `aim`, `retake`, `bhop` or `dm`. Endpoints without a recognized mode appear under Other. The All tab stays first. The other modes follow their total displayed player count in descending order, with configuration categories breaking ties. The selected mode survives a refresh. The detail card shows the original map file name from A2S, including its case and underscores. `HudTimeoutSeconds` releases input after inactivity (default 60, range 10–300). Input capture starts after the first screen is sent. Until a client has clicked a HUD control on this map and configuration, ten seconds without interaction closes the HUD, releases input and sends the private chat list. This also applies if the player simply reads the first screen. The server receives button clicks but no client layout-loaded acknowledgement.

To rebuild the VPK on Windows, install Python and Pillow, then run `python tools/build_hud.py --cs2 "<CS2 installation directory>"`. The build reuses stock map images from the game and packs eight custom JPEG textures from the approved previews. Run the managed and loopback UDP checks with `dotnet run -c Release --project tests/Servers.LogicTests`.

---

## ⚙️ Configuration

Config is generated on first run:
```json
{
  "ChatPrefix": " {green}[!servers]{default}",
  "CommandNames": [ "servers" ],
  "QueryTimeoutMs": 900,
  "CacheTtlSeconds": 5,
  "AdvertIntervalSeconds": 120,
  "Language": "en",
  "CountBots": false,
  "EnablePanoramaHud": false,
  "HudTimeoutSeconds": 60,
  "Servers": [
    { "Name": "Public #1", "Address": "127.0.0.1", "AliaseAdress": "127.0.0.1", "Port": 27015, "Mode": "mirage" },
    { "Name": "Public #2", "Address": "127.0.0.1", "AliaseAdress": "127.0.0.1", "Port": 27016 }
  ]
}
```

- **ChatPrefix** – text prefix with colors (`{green}`, `{default}`, …).
- **CommandNames** – command(s) registered for players.
- **QueryTimeoutMs** – UDP query timeout in ms (200–5000).
- **CacheTtlSeconds** – how long results are cached (0–30s).
- **AdvertIntervalSeconds** – how often (in seconds) a random online server is advertised to all players (0 = disabled).
- **Language** – `en`, `ru` or `sk`.
- **CountBots** – legacy JSON and TOML configs can contain either value. Player counts always exclude bots, and saving the config writes `false`. Slots occupied by bots still count toward server capacity.
- **Servers** – list of endpoints. `Address` is used for queries and `AliaseAdress` is shown to players alongside `Port`.

---

## 🎨 Colors in translations

You can use color tags in `lang/en.json` or `lang/sk.json`:

Example:
```
"{green}{0}. {white}{1} {grey}| map {lightblue}{2} {grey}| players {white}{3}/{4}"
```
The `{color}` tags will be replaced by `ChatColors` codes automatically.

---

## 📩 Contact
- **Discord:** `tichotm`

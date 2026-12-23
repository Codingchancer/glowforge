# GlowForge

A free, lightweight Windows app for RGB lighting **and** fan control, built as a replacement for SignalRGB. No account, no ads, no paywall.

It's a small native .NET 10 app with its own USB, HID and I2C drivers, so most devices work without the maker's software running.

## Features

**Lighting**
- 20 effects: Solid Color, Rainbow Wave, Spiral Rainbow, Gradient, Breathing, Color Cycle, Plasma, Aurora, Fire, Digital Rain, Twinkle Stars, Sweep, Audio Spectrum, Audio Pulse, Music Rainbow, Screen Ambience, Key Ripple, Key Glow, System Monitor and Game Events.
- Layers: stack effects and limit each one to a zone.
- A canvas where you place each device where it really sits in the case, with snapping, zoom (Ctrl+wheel) and undo/redo.
- Profiles that switch on their own when a game or app starts.
- ARGB fans and strips can't report their LED count, so Devices › a header › Count lights it green up to a number you change with the arrow keys: stop when the white LED is the last one.
- Screen Ambience mirrors any monitor onto your LEDs.
- Game Events reacts to health, flashbangs, kills and the bomb timer in CS2, Dota 2 and League of Legends.

**Fans**
- Curves based on CPU, GPU or any other sensor, plus shared Silent, Balanced and Performance curves for all fans at once.
- Automatic switching: Performance in games that work the GPU or CPU hard, Balanced while you use the PC, Silent when you're away and no game is running (Cooling page).
- Calibration finds each fan's lowest and highest speed.
- A safety guard hands the fans back to the BIOS if GlowForge crashes, is killed or freezes.
- Lian Li UNI hubs and NZXT Kraken coolers (fans, pump, liquid temperature) on the same page (Settings › Add devices › Fan hubs and AIO coolers).

**Also**
- A Monitoring page with temperatures, load and sensor history.
- A Wireless page with battery and settings for Logitech LIGHTSPEED headsets and mice (PRO X 2, G502 X).
- Tray icon, hotkeys and pause.
- Game mode: in full-screen games the GPU lights hold their colour, sensors are read less often and GlowForge's threads run at low priority (Windows EcoQoS), so frame times stay smooth.
- Device plugins: drop a JavaScript file in `plugins\` to add a USB HID device (see [docs/Plugins.md](docs/Plugins.md)).
- A local REST API, an MCP server for AI assistants, WLED and E1.31 output, and an OpenRGB SDK server.

## Supported hardware

| Device | How |
|---|---|
| Gigabyte RGB Fusion 2 boards (IT5702), board LEDs and ARGB headers | Built-in USB HID driver |
| Corsair K70 RGB MK.2 | Built-in USB HID driver |
| Gigabyte RTX 4070 SUPER (Gaming OC, Aero OC, Eagle OC) | Built-in, over NVIDIA's NVAPI I2C |
| Windows Dynamic Lighting (LampArray) devices | Built-in |
| WLED / E1.31 controllers | Network (Settings › Add devices) |
| Philips Hue colour lights | Bridge's local API (Settings › Add devices › Philips Hue, press the link button once) |
| Govee lights and strips | Govee LAN API (turn on LAN Control in the Govee app; Settings › Add devices › Govee) |
| LIFX bulbs and strips | LIFX LAN protocol (Settings › Add devices › LIFX) |
| Nanoleaf panels | Nanoleaf OpenAPI (Settings › Add devices › Nanoleaf, hold the power button 5 s to pair) |
| Razer devices | Razer Chroma SDK (needs Razer Synapse; Settings › Add devices › Razer) |
| SteelSeries per-key keyboards | SteelSeries GG's GameSense API (needs GG; on by itself when a SteelSeries keyboard is plugged in) |
| Corsair devices | iCUE SDK (needs iCUE running and `iCUESDK.x64_2019.dll` from Corsair's SDK next to GlowForge.exe; Settings › Add devices › Corsair iCUE) |
| MSI boards and devices | Mystic Light SDK (needs MSI Center; Settings › Add devices › MSI) |
| ASUS Aura devices | Aura's COM interface (needs Armoury Crate; Settings › Add devices › ASUS) |
| Logitech G devices | Logitech LED SDK (needs G HUB; one colour per device) |
| Lian Li UNI hubs (SL, AL, SL V2, AL V2, SL Infinity) | Built-in USB HID driver (fan speeds only) |
| NZXT Kraken X53/X63/X73, Z, 2023, 2024 | Built-in USB HID driver (pump and fan speeds, liquid temperature) |
| Any USB HID device | A JavaScript plugin in `plugins\` |
| Kingston FURY Beast/Renegade RGB DDR5 | SMBus through PawnIO (admin; only sticks whose SPD says FURY RGB are touched) |
| Anything OpenRGB supports | Optional, through OpenRGB's SDK server |
| Fan headers on most boards | LibreHardwareMonitor + PawnIO |

## Requirements

- Windows 10 or 11, 64-bit
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), only for builds from source (the setup exe includes it)
- Fan control only: run as administrator and install the [PawnIO](https://pawnio.eu) driver
- Close SignalRGB, iCUE, RGB Fusion and OpenRGB first, so they don't fight over the devices

## Install

Download `GlowForge-Setup-<version>.exe` and run it. It installs to Program Files (Windows asks for your permission once), adds a Start menu entry and an entry under **Settings › Apps** to uninstall it. Tick **Control fans** to install the PawnIO driver (the official, signature-checked setup) for fan control. **Just run it** starts it without installing.

Make the setup file with `.\tools\publish.ps1 -Setup` (a single self-contained exe, no .NET needed).

**Updates:** the installed copy checks GitHub for a new release a minute after it starts and every 6 hours after that. When one is out, it downloads that release's setup and installs it. The download must come from this repository's releases and match the SHA-256 that GitHub lists for it. GlowForge closes cleanly for a few seconds (fans back to the BIOS) and starts again on the new version, and settings stay. While a full-screen game is in front, it waits until the game ends. Use Settings › Updates to pick **Install updates by themselves** (the default), **Ask me first** or **Don't check**, or to press **Check for updates now**. Builds from source and portable copies never update themselves.

GlowForge always runs as administrator (fan control needs it). Setup asks once and makes the
"GlowForge Admin Launch" task, so later starts go through it with no UAC prompt. That task is only made for a copy in
Program Files, where no other program can replace the exe; a copy anywhere else asks at each start.

It also closes apps that fight it over the same lights and fans (SignalRGB and its service, FanControl, iCUE,
RGB Fusion, Gigabyte Control Center, OpenRGB unless GlowForge uses it), at start and every 15 s.
Turn that off in Settings › Close apps that fight GlowForge. Synapse, SteelSeries GG and G HUB are never closed.

## Build and run

```powershell
dotnet build -c Release
.\bin\Release\net10.0-windows10.0.22621.0\GlowForge.exe
```

To make a release zip in `dist\` (add `-SelfContained` to include .NET):

```powershell
.\tools\publish.ps1
```

To run the tests:

```powershell
cd tests; dotnet test
```

## Command line

| Option | What it does |
|---|---|
| `--minimized` | Start in the tray |
| `--exit` | Close the running copy cleanly (fans back to BIOS, lights off) |
| `--mcp` | Run as an MCP server over stdio |
| `--uninstall` | Remove the installed copy, its shortcuts and startup entry |
| `--probe` | Write a hardware report to `probe.txt` (`--gpu-scan`, `--fans` for more detail) |

## Settings and logs

Settings live in `glowforge.json` next to the exe, with automatic backups in `backups\`. If something goes wrong, check these files next to the exe:
- `devices.log`: device scans and dropouts
- `fans.log`: fan control and the safety guard
- `crash.log`: errors

## Local API

The API is off by default. Turn it on in Settings. It runs at `http://localhost:47330/api/v1` and needs the bearer token from Settings. You can read the lighting state, sensors and fans, and change the profile, brightness, pause and fan modes.

## Notes

- GlowForge contains no OpenRGB code. It only talks to OpenRGB's network server when you turn that on.
- The GPU driver never sends the command that writes to the card's flash memory.

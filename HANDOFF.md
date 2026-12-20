# GlowForge — handoff for the next developer

GlowForge is a free replacement for SignalRGB. It is a .NET 10 WinForms app with its own USB, HID and I2C drivers, so it does not need OpenRGB. This file has everything you need to continue it with Claude Code.

---

## 1. Setup (do this first)

**Requirements:** Windows 11, the .NET 10 SDK, and Claude Code (CLI or the desktop app).

**Claude Code plugins to install** (in Claude Code run `/plugin`, or in the desktop app go to Settings → Plugins):

| Plugin | Why |
|---|---|
| **frontend-design** (Anthropic) | Visual direction for the UI redesign |
| **UI Design Review** (UXKIN) | `/review` and `/polish` on screenshots of the app; UXKIN's own MCP server is optional |
| **Design** (Anthropic, knowledge-work) | Design critique and accessibility review |

The **deep-research** skill (built into Claude) was used for the reports in `reports/`. Use it again for new hardware.

**Put this in a `CLAUDE.md` next to this file** so Claude follows the rules from day one:

```md
- Read HANDOFF.md first.
- Never send 0xAA to the GPU RGB chip (it writes to the card's flash).
- Never kill GlowForge with Stop-Process while it drives the GPU; close it normally (tray > Exit).
- Close SignalRGB, iCUE, RGB Fusion and OpenRGB before testing on real hardware.
- Fixes must not break other features. Check UI changes with a screenshot.
- Keep answers short.
```

---

## 2. Build and run

```powershell
cd glowforge
dotnet build -c Release
bin\Release\net10.0-windows10.0.22621.0\GlowForge.exe
```

- `GlowForge.exe --exit` closes a running copy cleanly (fans back to BIOS, lights off), even one running as admin.
- `GlowForge.exe --probe` lists HID devices and the GPU's PCI IDs in `probe.txt` (read-only, safe). `--probe --gpu` also tests the GPU RGB handshake.
- Settings are stored in `glowforge.json` next to the exe.
- If no supported device is found, it shows demo devices, so the UI works on any PC.
- It is not a git repo yet. Run `git init` first so changes can be undone.

---

## 3. Target hardware (the PC it was built for)

| Part | Details | Driver |
|---|---|---|
| Motherboard | Gigabyte B550 GAMING X V2, RGB chip ITE IT5702 (USB `048D:5702`) | `Drivers/GigabyteFusion2.cs` |
| ARGB header D_LED1 | Phanteks XT Pro Ultra case: 4 × M25-140 fans, 12 LEDs each, chained = **48** | (same) |
| ARGB header D_LED2 | Thermalright Peerless Assassin 120 SE ARGB: 2 fans on a splitter (mirrored) = **8** | (same) |
| Keyboard | Corsair K70 RGB MK.2 (`1B1C:1B49`) | `Drivers/CorsairK70.cs` |
| GPU | Gigabyte RTX 4070 SUPER Aero OC (PCI `10DE:2783`, subsystem `1458:4139`) | `Drivers/GigabyteGpu.cs` |
| Logitech G devices | through Windows Dynamic Lighting (none found yet) | `Drivers/LampArrayDriver.cs` |
| CPU | Ryzen 7 5700X3D | (sensor effect) |

On a different PC, run `--probe` first and add drivers for the devices it lists.

---

## 4. Code map (about 4,300 lines)

```
Program.cs              entry: --probe, single-instance lock, --minimized
Engine/
  Canvas.cs             160x100 RGBA canvas, colours, bilinear sampling
  Effects.cs            19 effects (Solid, Rainbow, Plasma, Fire, Spectrum, Screen, Ripple, KeyGlow, System...)
  Params.cs             effect settings (float/colour/bool/choice) + save/load
  Devices.cs            RgbDevice, layout on the canvas (position, rotation, shape), LED positions
  Profiles.cs           Layer, Profile (per-app auto switch), AppConfig (glowforge.json)
  Inputs.cs             audio (WASAPI loopback + FFT), screen capture, NVML sensors, keyboard hook
  LightEngine.cs        render loop (60 FPS), layers + blend modes, ONE SENDER THREAD PER DRIVER, blackout on exit, ARGB header test
Drivers/
  Driver.cs             IRgbDriver: Detect, Send(device, colours), Flush, AlwaysSend, Close
  Hid.cs                SetupAPI enumeration, overlapped HID read/write/feature reports
  GigabyteFusion2.cs    IT5702: feature report 0xCC; per-LED packets 0x58/0x59, 19 LEDs each; onboard static 0x20 + commit 0x28
  CorsairK70.cs         65-byte output reports, 3 colour planes, commit 07 28; 07 04 01 hands control back on close
  GigabyteGpu.cs        NVAPI I2C at address 0x71, 5 zones, throttled to 80 ms, NEVER 0xAA
  LampArrayDriver.cs    Windows.Devices.Lights.LampArray
  Probe.cs              --probe output
OpenRgb/OrgbClient.cs   optional OpenRGB SDK client (off by default)
UI/                     MainForm (top bar, device list, canvas, layers, settings menu, tray), CanvasView, ParamPanel, Theme
reports/ + research_notes/   research done so far (read these)
```

The drivers were written from protocol facts in the OpenRGB documentation. **No OpenRGB code was copied**, because OpenRGB is GPL. Keep it that way.

---

## 5. Current status (20 Dec 2026)

**Confirmed working on the real hardware:** board, both ARGB headers, keyboard, GPU, key ripples.

**Speed:**
- Effects render at 59 FPS.
- The keyboard updates about 60 times a second, and the board plus fans about 59. That rate needs the real LED counts (48 and 8). With the 60 + 60 fallback it was only 31.
- The board chip takes about 4 ms per 64-byte packet and needs one packet per 19 LEDs. SignalRGB sends the same packets and has no trick to go faster.

**Known problem:** after GlowForge was force-killed several times, the GPU RGB chip stopped answering. NVAPI returns -1 on every read and write. A full shutdown (not a restart) with the power off for about 10 seconds should reset it. Check with `--probe --gpu`.

**Not done:** an installer.

### Update (20 Dec 2026, later the same day)

- **Git:** the folder is a git repo now (`main`), with `.gitignore` (bin, obj, probe.txt, glowforge.json) and `CLAUDE.md`.
- **Fan control (built, not yet tested on the real fans):** `Engine/Fans.cs` + `UI/CoolingPanel.cs`, reached with the **Cooling** button in the top bar. It uses LibreHardwareMonitorLib 0.9.6 with PawnIO, and only the board's Super I/O headers (GPU fans left alone). Each header has a card with BIOS curve / fixed speed / temperature curve (CPU, GPU, hottest of both, or any sensor), a minimum %, a live chart and a 3 s spin test.
- **Fan safety layer:** every header starts on **BIOS curve**, so nothing changes until you pick a mode. Speeds never go below 20%. A curve whose sensor is lost for 5 s goes to 100%. Curves only lower the speed after a 3 °C drop. Any LHM error hands every fan back to the BIOS and stops control. The BIOS gets the fans back on exit, logoff and shutdown, unhandled exceptions and sleep, and settings are re-applied after wake. Control is refused while SignalRGB (or its service), FanControl or Gigabyte Control Center runs.
- **Admin:** fan control needs administrator rights (PawnIO). The Cooling page has a "Restart as administrator" button (`--elevated-restart`). "Start with Windows" still starts without admin, so fans stay on the BIOS curve after boot. A scheduled task that runs with highest privileges would fix that.
- **Lighting fixes:** lights go off on sleep and every device is set up again on wake. The status bar's per-device rate now counts only frames that really reached the device. A device that keeps failing is reported and rescanned. "Pause lighting" really pauses now, and the Rescan crashes are fixed.
- **GPU:** `GlowForge.exe --probe --gpu-scan` reads 0x71 on I2C ports 0–3 and sends the 0xAB handshake only where a read worked (never 0xAA). Run it after the power-off reset if the GPU still doesn't answer.
- **Fan control confirmed on the real PC:** LHM finds the Super I/O chip as **ITE IT8688E** with 5 headers (CPU Fan, System Fan #1–#3, CPU Optional Fan), each with RPM and control. It needs (a) GlowForge running as admin, (b) the SignalRGB service stopped (its real name is `SignalRgb.Service`, set to Auto, so it returns after a reboot) and (c) PawnIO installed with **its official installer** (`winget install --id namazso.PawnIO -e`). A PawnIO driver that another app put in the driver store isn't enough: LHM only uses PawnIO when `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO` exists. `fans.log` next to the exe shows what LHM found.
- **UI redesign, first pass (commit ed23b8b):** navy theme from section 6, a left icon sidebar (Lighting, Cooling, Settings), a bottom player bar (profile name, status, previous/pause/next profile, brightness, and a thin live strip of the real LED colours), rounded cards, flat sliders (`UI/Controls.cs`) and a dark title bar. It was built with the frontend-design skill. **`/ui-design-review:review` has not been run yet**, because the plugin was installed mid-session and loads only in a new session. Not done yet: the Effects card-grid page, the Devices page and owner-drawn list highlights (lists still use the Windows blue selection).
- **`/ui-design-review:review` run (20 Dec 2026):** fixed the Windows-blue list selection (`ThemedCheckedList`), the dead Selected-device controls (hidden until a device is picked), the bare Cooling page without admin (card + rounded `PillButton`) and the two-line player-bar status (one line; per-device rates in its tooltip). **Still open from the review:** Effect settings card clips the last slider and uses the light Windows scrollbar; device names cut off with no tooltip; profile toolbar has the native combo arrow, square buttons and an un-styled Delete; a repaint flash when switching pages; crowded canvas labels ("IT570…"). Keyboard focus order wasn't checked.
- **Still open:** fan calibration (finding each fan's real stall speed), a watchdog for a hard kill (if the process is killed, the fans stay at their last speed until reboot), a monitoring page, the UI redesign.

---

## 6. What to build next (from `reports/SignalRGB features and fan control.md`)

1. **Fan control**, which SignalRGB can't do on Gigabyte boards.
   - Use **LibreHardwareMonitorLib 0.9.6** (NuGet, MPL-2.0) with the **PawnIO** driver. It is signed and already installed on the target PC, but stopped.
   - Do **not** use WinRing0 (Defender flags it) or LHM's new "HAWK" driver (too new).
   - The board has 1 ITE Super I/O chip (probably IT8688E) with 5 controllable fan headers: CPU, SYS1–3, CPU_OPT.
   - It needs admin rights.
2. **Fan safety layer, shipped together with #1:**
   - Call `SetDefault()` to hand control back to the BIOS on exit, logoff and unhandled exceptions.
   - Re-apply settings after sleep.
   - Keep the speed at 20–30% or more.
   - Go to 100% or back to BIOS control if a sensor fails.
   - Add a "spin test" so the user can name which fan sits on which header.
3. **Lights off** on sleep, shutdown and display off (SignalRGB doesn't have this).
4. **Monitoring page** (CPU and GPU temperatures, fan speeds).
5. Automation rules (trigger → action), effect playlist, per-device colour calibration, local REST API (for Stream Deck or a phone remote), game hooks (CS2 GSI, the LoL client API), WLED and Hue.

**UI redesign plan** (details in `research_notes/SignalRGB features and fan control/ui_design.md`):
- Navy theme: background `#0D1323`, cards `#1D2644`, accent `#5664B1`, 8 px rounded corners.
- Dark title bar via `DwmSetWindowAttribute(20)`. Skip Mica; it breaks WinForms child controls.
- Left icon sidebar (Segoe Fluent Icons): Lighting, Effects, Devices, Cooling, Monitoring, Settings.
- Bottom "now playing" bar: effect name, pause, brightness, profile.
- Effects page as a card grid with small live previews. Animate only visible cards.
- Cooling page in FanControl style: one card per fan and per curve.
- Keep it compact and use little RAM. SignalRGB is criticised for 2–5 GB of RAM, ads and paywalls.

---

## 7. Starter prompt for Claude Code

> Read HANDOFF.md and the two files in reports/. Then add fan control to GlowForge using LibreHardwareMonitorLib 0.9.6 with PawnIO, including the safety layer from section 6.2, on a new "Cooling" page. Don't change the lighting drivers. Build it, run it, and show me a screenshot.

For the UI:

> Use the frontend-design skill and the UI plan in HANDOFF.md section 6 to redesign GlowForge's main window. Keep all features working. Take a screenshot after each step, and run /ui-design-review:review on the result.

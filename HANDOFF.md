# GlowForge: handoff

GlowForge is a free, native replacement for SignalRGB: RGB lighting **and** fan control in one small .NET 10 WinForms app. It has its own USB, HID and I2C drivers, no OpenRGB, no account and no ads. The goal is to match every SignalRGB feature while being much lighter and faster; see `reports/SignalRGB deep dive for GlowForge.md`.

This file was last brought up to date on **21 Dec 2026, evening** (after PR #2). Read all of it before you change anything, and start with section 0, which lists what changed since the older sections were written. Where an older line disagrees with section 0, section 0 is right.

**Where things stand right now:**
- Phase 0–4 are done. Phase 5 (connect): API, MCP, WLED, E1.31 and the OpenRGB SDK server are done. Phase 6 (ship): settings safety, profile files, a portable release zip and the setup exe are done (section 8). Tests: `cd tests; dotnet test` (21 tests, Windows only).
- **Waiting for the user** (each needs a UAC prompt, a download, hardware or a button press):
  1. ~~fantest + calibration~~ done 2026-12-20: fantest PASS on all 4 kill paths. Calibrated: CPU Fan never stops (292 RPM at 0%, 1487 max), System Fan #1 stops below 5% (1461 max), System Fan #3 stops below 5% (1471 max). Fan #2 has no fan; CPU Optional skipped (may be a pump).
  2. GPU RGB scan after a full power-off (unchanged from before).
  3. Try the Game Events effect in a real CS2/Dota 2/League match (Settings › Set up CS2 and Dota 2 first).
  4. ~~An installer~~ built 21 Dec (see section 0); the elevated install into Program Files is still untried.
  5. Hue: pairing needs the bridge's link button; the Entertainment API needs DTLS.
  6. Chroma: install Razer's Chroma SDK Core to test RazerSdkReader (see the report) before building UI for it.
  7. Artemis or another OpenRGB-protocol app against Settings › Share devices.
- The running copy is the real build in `bin\Release\…` (started without admin on 20 Dec 2026, settings migrated to v2 with a backup in `backups\`).
- The user asked (20 Dec 2026) to go through all phases in one run until the 5-hour usage reached 98%, without asking them anything while they were away.
- UI Design Review is enabled on the account, but it was enabled mid-session, so its command didn't load there. Its skill files are on disk under `%LOCALAPPDATA%\Claude-Data\…\rpm\…\plugin_01FHqM1TTEjJH1AWW2LfSrkT\skills\ui-review\SKILL.md`; Phase 2 followed that file by hand. In a new session `/3d633e8a-5eb0-4e7e-a7cc-826df3151b9c:review` should work.
- GlowForge is running the latest build **without admin** (fan cards only show with admin; it gets admin from the startup task at the next logon).
- **Session of 20 Dec 2026, in order:** Phases 3–6 built and committed; a code review of everything since `986bc18` found 4 real bugs, all fixed in `7ead5e3` (screen grab held a lock during AcquireNextFrame; OpenRGB server kept serving clients after being turned off; partial OpenRGB updates applied brightness twice; temperature rules got no sensor data without admin). Then fantest passed and three fans were calibrated (item 1 above); the fan card now says "Never stops" for a fan that still turns at 0% (`c7377bf`).
- **Open small items for the next session:**
  - Fixed 20 Dec 2026: the Cooling fan cards now sit in the themed `ScrollPanel` (the flow panel sizes its own height on Layout); the Game Events settings start with a hint and a "Set up CS2 and Dota 2" button (`ParamPanel.GameHint`, `MainForm.SetUpGames`); team colour labels shortened so they aren't cut off. Non-admin views checked by screenshot.
  - Still to check with a screenshot **as admin** (ask the user): the Cooling fan cards in the new scroller, and the calibration "Never stops" text.
  - **Window resizing (21 Dec 2026):** the user found dragging the window edge laggy, then "not 60 FPS". Measured with `tools/resizetime.ps1` (fakes a drag: WM_ENTERSIZEMOVE, 8 px SetWindowPos steps, WM_EXITSIZEMOVE; `-Exe` picks the copy; a non-admin script can't resize the admin copy). Findings: an empty WinForms window takes ~2.7 ms per step, **every child control that moves or resizes costs ~1 ms**, batching moves with DeferWindowPos cuts that to about a third. What was done: the player bar is one self-drawn control (`PlayerBar.cs`, was 12 controls); `ScrollPanel` draws its own bar and raises `Scrolled` only on a real scroll; `DockPanel`/`BatchDock` (Widgets.cs) dock children with one batched move, used by MainForm, the pages, `RoundPanel` and inner panels; `HRow` replaces header TableLayoutPanels; device-row buttons sit in one holder; full-width text labels keep their size mid-drag and are sized on release; mid-drag the canvas draws a snapshot, card/LED animations pause, the sensor table repaints only rows in view and device rows skip the LED glow (`LiveResize` in Widgets.cs). Started at 30–80 ms per step on every page. Profiling aids: `GLOWFORGE_PERF=1` (`UI/PerfProbe.cs`, writes perf.txt), and the "Bitmap region is already locked" crash was fixed on the way (`LightEngine.CopyPreview`). If a page is still slow: count the controls that move on a width change and remove or batch them. Watch out: an AutoSize `DockPanel` must keep the normal engine (BatchDock can't report a content size; the admin-only fan cards collapsed to empty boxes once, fixed in `f87c09b`).
- **Idea kept for later (user, 21 Dec 2026), not started:** make GlowForge work for anyone who downloads it. (1) Publish a self-contained single-file exe (no .NET install). (2) A first-run setup that detects the PC's hardware and offers, each with a button: the PawnIO driver (fan control; official signed installer, one admin prompt), OpenRGB as a separate download for RGB hardware without a built-in driver (keeps GPL out of GlowForge; we already talk to its SDK server), and vendor SDK bridges when iCUE / G HUB / Razer Synapse are installed; show which devices it found and which it can't drive. Limits to tell users: some devices have no public protocol, vendor SDKs need the vendor app running, fans need admin. Wait for the user to say go.
- **Automating the admin window:** pressing buttons in the elevated GlowForge via UIA/MSAA from an elevated script did not work (the Calibrate dialogs never opened). Calibration was done by the user clicking. `tools/fantest.ps1` itself works fine through `Start-Process powershell -Verb RunAs` (one UAC prompt); give it a copy of the bin folder as `-Dir`.
- The GPU RGB chip still doesn't answer. **Next step:** the user shuts the PC down with the power off for ~10 s, then run `--probe --gpu-scan` (section 7, item 1).

---

## 0. Changes since the sections below were written (21 Dec 2026)

### Automatic fan curve switching (23 Dec 2026)

- `Engine/FanAuto.cs` decides game / normal / away; `FanService.PickAuto` turns that into a shared curve that overrides `FanSetting.CurveId` in `Apply` while it's on. The fans' own settings are never changed, and floor, ramp, lost-sensor and guard logic run after it. Only fans in "Shared" mode follow. Off by default; the card is `UI/FanAutoCard.cs` on the Cooling page.
- A game is a program from a known game folder, Roblox, Minecraft (Java with a GLFW30 window), the user's own list, or any other full-screen program that isn't in `NotGames` (browsers, players, tools). Leaving takes 15 s (alt-tab), closing is at once, and a game showing on another monitor still counts. A game in front beats "away", because a gamepad isn't input to Windows.
- The game curve also needs load: the busier of `GPU Core` and `CPU Total`, averaged over ~10 s, must reach `GameLoad` (50%, 0 = every game); it lets go after a minute under 70% of that. A lighter game gets the normal curve, or the away one. No load reading counts as heavy.
- "Follow another fan" curves are refused here (`Usable`): a fan could end up following itself.
- Tested with `tests/FanAutoTests.cs` and a fake fan port through `Control`; not yet on real fans or in a real game.

**Merged in PR #1 and PR #2 (21 Dec 2026), mostly not tried on real hardware:**
- **Game-safe engine** (`Engine/GameMode.cs`, `d2e9e4b`): per-thread QoS (High while colours change, Eco when still). Game mode, on by default: with a full-screen app in front, the GPU RGB chip and the FURY RAM keep their colour (no I2C/SMBus traffic) and sensors are read every 2 s. NVIDIA sensor reads share the NVAPI I2C lock. Key effects use Raw Input.
- **Network lights** (`Drivers/Govee.cs`, `Lifx.cs`, `Nanoleaf.cs`): official LAN APIs, change-only, rate-limited; only scanned when turned on (Settings › Add devices).
- **Makers' SDK bridges** (`Drivers/VendorSdk.cs`): Corsair iCUE v4, MSI Mystic Light, ASUS Aura (COM), Logitech LED SDK via G HUB. Each off until turned on; they load the maker's installed library (none shipped). With the iCUE bridge on, iCUE isn't closed as a conflict and the native K70 driver steps aside.
- **SteelSeries** (`Drivers/SteelSeries.cs`): GameSense API; on by itself while a SteelSeries keyboard is plugged in (`AppConfig.SteelSeriesAuto`), until the Settings switch is used.
- **Device plugins** (`Drivers/Plugins.cs`, `docs/Plugins.md`): `plugins\*.js`, each in its own capped Jint engine, HID only.
- **Fan hubs and AIO coolers** (`Engine/FanHubs.cs`): Lian Li UNI SL/AL/SL-Infinity/SL V2/AL V2 (fan speeds only, **no lighting**) and NZXT Kraken X/Z/2023/2024. Off until Settings › Add devices › Fan hubs and AIO coolers. Every fan output is now an `IFanPort`.
- **LED counter** (`UI/DevicesPage.cs`, `LightEngine.RenderCount`, `89cc840`): Devices › an ARGB header › Count drives the header with room for `AppConfig.CountMax` (300) LEDs and lights it green up to the number in the box (arrow keys change it), then saves it to `ArgbLeds`.
- **Kingston FURY RGB DDR5** (`Drivers/FuryRam.cs`, `f4ae185`): SMBus through LHM's PawnIO module (admin). On by default (`AppConfig.Ram`), but nothing is written unless a stick's SPD says FURY RGB.

**Fixed 21 Dec 2026, evening (user reports; compiled, not yet tried on the PC):**
- **LED counter lagged everything:** the IT5702 driver resent every 19-LED packet of a changed device, so each step of the counter sent 16 packets (~64 ms) and the board and the other header waited behind it. `GigabyteFusion2Driver.Send` now sends only the packets whose LEDs changed (each packet carries its own offset). This also cuts USB traffic for effects that change part of a strip.
- **RAM didn't update at 60 FPS:** `FuryRamDriver` was capped at 10 frames/s and slept 10 ms after every register (36 colour registers per stick, so 0.4 s for a full change). Now: up to 60 frames/s, no frame at all when nothing changed, register writes back to back inside the transaction, ~10 ms kept only after the closing write (without blocking), and a pace that grows 1 ms whenever the controller misses a write and shrinks after 300 clean frames. A rainbow changes all 36 registers per stick on every frame, so the real rate is set by the SMBus (OpenRGB users report the same slowness). Check `devices.log` and the status tooltip's per-device rate.
- **Lian Li O11 Dynamic Razer Edition not found (brother's PC):** it is a Razer device (`1532:0F13`), not a Lian Li one. Synapse lights it as a Chroma Link product (5 virtual LEDs; the first is the colour of the whole case). `ChromaDriver` now turns Chroma Link on by itself while that case is plugged in (`AppConfig.ChromaAuto`, like `SteelSeriesAuto`), names the device after the case, and Settings shows it ticked; the first click on any Chroma kind keeps what was on and turns the automatic switching off. Needs Synapse running with Chroma apps allowed. A native Razer HID driver would need protocol facts that weren't found (OpenRGB and openrazer have no confirmed entry).
- **Deep check (21 Dec 2026, evening), fixed:**
  - Fan guard covered only the first Super I/O chip, while headers on a second chip (common on AM5 boards) were marked guarded. After a hard kill those fans kept GlowForge's speed. `fans.restore.json` is now a list, one entry per chip (old single-chip files still read); a header whose chip LHM's internals can't be read is no longer counted as guarded.
  - IT5711 boards have a third ARGB header that was never driven. D_LED3: direct packets `0x62`, byte order from the `0x61` reply at bytes 4..7, strip-mode bit `0x08` (sent as `0x32 0x0B`). No `0x34` count for it: Settings or Count (default 60). Protocol facts from a public IT5711 write-up (ClosedRGB PR 6), no code copied. **Not tried on a 5711 board yet.**
  - `HidDevice.SetFeatures` waited forever on a controller that stopped answering; it now cancels after ~1 s.
- **Deep check, still open:**
  - ~~IT5711 onboard LEDs ignored~~ Done 21 Dec: on IT5711 the board colour also goes out as direct packets to `0x64` (I/O cover) and `0x65` (chipset), 32 LEDs each, byte order from the `0x61` reply at 12..15 and 16..19, and the `0x28` apply mask includes zones 9 and 10 (`0x600`). 10 board updates a second on that chip. **Not tried on a 5711 board yet.**
  - ~~"Close apps that fight GlowForge" closes FanControl every 15 s~~ Fixed in the second deep check: FanControl and SIV are only closed while a fan header is set to something other than the BIOS curve.
  - The fan chips on the B850 (Super I/O model) and whether LHM 0.9.6 supports them are unknown: read `fans.log` on his PC.
- **Auto updates from GitHub (21 Dec 2026)** (`Engine/Updater.cs`, `MainForm.UpdateTick`, `AppConfig.Updates` = Auto/Ask/Off, Settings › Updates):
  - **Check:** GitHub's public "latest release" API for `Codingchancer/glowforge`, a minute after start and then every 6 h. No token is needed.
  - **What counts as an update:** the tag (`vYYYY.MM.DD.N`) must be newer than the assembly version, which `publish.ps1 -Setup -Version` stamps in. The release must have a `GlowForge-Setup-*.exe` file with a `sha256:` digest.
  - **Download:** into `Program Files\GlowForge\update\`, from github.com (or GitHub's download host) only. Size and SHA-256 are checked against the API.
  - **Install:** runs the setup with `--install [--autostart]`. That path closes the running copy with the exit message (fans back to the BIOS), copies the new file in and starts it again through `--setup-admin`.
  - **When it updates:** only an installed, admin, single-file copy (`Updater.CanUpdate`). Auto waits while game mode is on. A failed download waits for the next check.
  - **Publishing releases:** every release reaches both PCs on its own within 6 h, so only publish builds that have been tried. The setup must be built with `-Version` set to the tag's number, or the installed copy keeps seeing itself as older and reinstalls the same release.
  - **Not tried on Windows yet.**
- **Screen Ambience colours (21 Dec 2026):**
  - **Linear-light averaging:** the capture downscale now averages in linear light. On the GPU, the mip texture is `B8G8R8A8_Typeless` with a `UNorm_SRgb` view; if the GPU can't auto-generate sRGB mips, it falls back to the old path. On the CPU, the box average uses a LUT. The average colour is linear too. Before, mixed areas came out too dark and muddy.
  - **Letterbox bars:** rows that are black from edge to edge no longer dim Main/Average colour.
  - **Brightness gain:** it scales all three channels together instead of clipping each one, so bright colours keep their hue.
  - **Reds came out pink (user report):** `ScreenFx.Match` applied the white balance before taking out a vivid colour's leftover white. Because green is cut more than blue (×0.75 vs ×0.85), every red kept a few percent of blue, and LEDs show that clearly. Now the white is removed first (from saturation 0.4 to 0.7 instead of 0.5 to 0.8), tints under ~7% are dropped for vivid colours, and the white balance comes last. It is now two effect settings, LED green balance and LED blue balance. Checked on paper: crimson (0.7, 0.3, 0.35) → pure red, while orange, purple and pastel pink stay mixed.
  - **Still open:** the LED white balance in `ScreenFx.Match` (green ×0.75, blue ×0.85) is tuned for the IT5702 fans and the K70. It is applied to every device, including Razer/SteelSeries/Corsair devices behind their makers' SDKs, which apply their own calibration. Per-device white balance would fix that. Also untried with Windows HDR on: legacy `DuplicateOutput` gives an SDR-converted image.
- **Screen Ambience, second pass (21 Dec 2026, night; user: "clear, real colours, perfect"):** based on how Hyperion/HyperHDR/Hue Sync do it (report in the project files: "Screen ambience LED colour accuracy"). All inside `ScreenFx`, `ScreenInput` and the capture, so other effects are unchanged.
  - **Sharper source:** capture is 128×72 (was 64×36) from a mip ≥192 px wide (240×135 on 1080p, Hyperion's 1/8 size).
  - **An area per LED, not a point:** the graded grid is box-averaged in linear light (setting "Area per LED": Small/Medium/Large ≈ 2/5/10% of the screen), so text and a cursor don't make LEDs flicker.
  - **Letterbox/pillarbox crop (Mirror):** symmetric bars below 5% brightness, held for 45 captured frames (~1.5 s), are cut off and the picture is stretched over the whole LED layout; the cut is undone at once when picture appears in it. Capped at 30% per side.
  - **Smoothing in linear light, scene-cut aware:** ~140 ms to settle by default (new key `smoothing`, 0.7; old profiles had 0.5), but a change bigger than ~0.18–0.45 (screen value) skips it, so cuts aren't late. Main/Average colour are smoothed the same way.
  - **LED gamma** ("LED contrast", default 1.6, 1 = old look): LEDs are linear, a monitor isn't, so mid-tones used to light up far too bright (washed out, low contrast). Brightness only; the colour mix from `Match` is kept. A dim real colour keeps at least 3/255.
  - **Skin and sand came out orange:** `Match` judged "vivid" in linear light, where every warm tone looks vivid (skin ~0.73), and took all their white out. It now judges on screen values (0.55–0.85), so faces, sand and pastels keep their soft tone and pinks stay pink; reds, oranges and crimson still lose their white (no pink reds).
  - Checked with a Linux harness (Engine files + stubs; renders the effect on synthetic screens): settles in ~4 frames at 30 fps, bars cut after 45 frames, ~2.2 ms per frame. **Not tried on Windows yet.**
- **Screen Ambience, third pass (22 Dec 2026):** measured on synthetic screens, now covered by `tests/ScreenAmbienceTests.cs`.
  - **Average first, grade after:** grading isn't linear, so grading each pixel first made detailed areas brighter and paler than a plain area with the same light (black/white detail 188 instead of 156).
  - **LED values are linear light:** they are blended and smoothed as they are, no longer put through the sRGB curve.
  - **Brightness above 1 eases off** (`g / (1 + (g - 1) * m)`) instead of clipping: at 3, everything over a third of full came out equally bright.
  - **Letterbox crop** no longer mixes the bar into the edge rows (dark rim).
  - Tried on the user's real screen (Desktop Duplication): 2.3 ms per frame, was 2.7. Not judged by eye on the LEDs yet.
- **Six new effects (21 Dec 2026, night; `Engine/EffectsNew.cs`):** Color Flow (three colours of your choice, a sunrise by default), Radar (sweep with a fading tail and blips), Cotton Candy, Ocean (layered waves with foam), Fireworks (rockets, bursts, gravity, drag, flickering embers, trails in linear light) and Nebula (domain-warped noise through 8 palettes: Nebula, Sunset, Ocean, Forest, Lava, Synthwave, Cotton Candy, Ice). Shared helpers: `PaletteLut` (palettes blended in linear light), `Noise` (gradient noise; smooth fields are worked out at 40×25 and scaled up). Each costs under 2 ms per frame. Our own code, looks inspired by popular SignalRGB effects.
- **Effects page: "Play" and "On top" filters, 15 more effects (21 Dec 2026, night; user asked for many more high-quality effects and those two categories):**
  - The Effects page's chips moved to a row of their own under the title and search (ten chips didn't fit beside them at the 1000 px minimum width). "Play" shows effects that play on their own, "On top" the overlays (`Effect.Overlay`); a wider gap separates them from the category chips. No screenshot yet (WinForms can't run here).
  - `Engine/EffectsPack.cs`, play on their own: Candlelight, Galaxy, Kaleidoscope, Retro Sunset (anti-aliased perspective grid), Thunderstorm, Silk, Plasma Globe, Interference, Color Waves. On top (`OnTopFx`, transparent where nothing glows): Sparkle, Lightning, Shooting Stars, Snowfall, Bubbles, Fireflies.
  - `Glow`: light added up in linear light with soft dots/lines and trails; `Show()` over a background, `Overlay()` as an on-top layer (alpha = brightest channel, so it adds light over whatever is below).
  - Each renders in under 2 ms per frame (Linux harness, 160×100).
- **Fixes made and tested on the brother's PC (21 Dec 2026, evening; came in as a zip, built there as v2026.12.21.11 from v2026.12.21.6):**
  - **~30 fps cause:** `Environment.TickCount64` moves in ~15.6 ms steps and `Thread.Sleep(1)` lasts ~15.6 ms on Windows. Driver pacing now uses `DriverHelp.NowMs()` (Stopwatch) and `DriverHelp.Wait()` (high-resolution waitable timer plus a short spin).
  - **SteelSeries Apex Pro TKL `1038:1614` over USB** (`Drivers/SteelSeriesApex.cs`, `AppConfig.SteelSeriesUsb`, on by default): one 643-byte feature report per frame (`0x3A`, key count, then usage code + RGB per key), 60 fps, no GG needed. `0x3B` hands the lights back to the keyboard at close. The GG driver leaves the keyboard alone while this one has it.
  - **O11 Dynamic Razer Edition `1532:0F13` over USB** (`Drivers/RazerHid.cs`, `AppConfig.RazerUsb`, on by default): 90-byte Razer feature reports, transaction id `0x1F`, 4 rows × 16 LEDs, custom frame `0F 03` per changed row, "show custom frame" `0F 02` sent once (sending it every frame made the case flicker). Interface 2 is a mouse collection: it opens only with a no-access handle (`HidDevice.OpenForFeatures`). Chroma Link auto-on skips a case this driver drives.
  - **FURY RAM:** a busy controller is polled every 0.5 ms instead of backing off 10 ms; 8 ms apply pause (a 4 ms pause gave ~55 fps but uneven timing, which looked worse). Steady ~49 fps measured. The rate is logged to `devices.log` for the first minute.
  - **Learned on that PC:** Razer Synapse must stay running (mouse settings), and its case effect must be Static: an animated one fights GlowForge and flickers. If Synapse re-applies an effect, restart GlowForge. Tested there: RAM, keyboard and case look smooth.
  - No Settings switches for `SteelSeriesUsb`/`RazerUsb` yet (glowforge.json only).
  - **Release numbering:** the brother's PC runs that local build, whose exe says version **2026.12.21.11**. The updater only installs a release with a higher number, so releases v2026.12.21.7 to .11 would never reach his PC. **The next release must be v2026.12.21.12 or higher** (or a later date).
- **Razer mouse on the Wireless page (21 Dec 2026, brother's Viper V3 Pro):** `Engine/RazerMouse.cs` reads battery (`07 80`), charging (`07 84`) and DPI (`04 85`) from the Viper V3 Pro / Pro SE (`1532:00C1`/`00C0`, SE `00DF`/`00DE`, transaction id `0x1F`) through a no-access handle on its first interface; read only, polled every 60 s (15 s while asleep). `Mice` shows whichever of the Logitech and the Razer mouse is there. Protocol facts from the openrazer device notes, no code copied. **Not tried on his PC yet:** if it doesn't show, `devices.log` says whether the mouse was found.
- **Wireless page shows only what is plugged in (user report):** the brother's PC showed the user's Logitech mouse card (empty, "no receiver"). `HeadsetPage.ShowFound()` now shows a card only for a headset/mouse whose receiver is found, at half width when alone, and a short note when there is none. Page title is now "Wireless". No screenshot yet (can't run here).
- **Mouse DPI didn't follow the DPI button (user report):** the mouse was read once a minute and doesn't announce a DPI change. While the Wireless page is open (`Mice.Watching`), Logitech and Razer mice are now read every 2 s, and the page only repaints when something changed. Battery still updates by itself on Logitech (its events) and once a minute otherwise.
- **Updater asked but installed anyway (user report):** in v2026.12.21.6 "Check for updates now" queued the release and then asked; in Auto mode the next timer tick installed it while the dialog was still open. PR #8 stopped queuing it on a manual check; now the update tick and the tray balloon also wait while the dialog is open, and only one dialog can open.
- **App icon (21 Dec 2026):** the exe had no icon of its own (only a 32 px one drawn at run time for the window), so the taskbar showed a blank/generic one. `GlowForge.ico` (16–256 px, same design, made by `tools/make-icon.py`) is now the exe's `ApplicationIcon` and an embedded resource that `Theme.MakeIcon()` loads for the window and tray. Not checked on Windows yet.
- **Third deep check (21 Dec 2026, night):** reviewed the merged USB drivers (Razer case: report layout and checksum match the protocol notes; Apex: report layout, key names match the key effects), `DriverHelp.Wait`, and the RAM merge. Fixed: plugins still paced with `TickCount64`, so a plugin asking for 60 FPS got ~30; they now use `DriverHelp.NowMs()` with a gate at 80% of the gap. The network lights (Govee 100 ms, LIFX/Nanoleaf 50 ms gaps) aren't affected enough to matter.
- **Second deep check (21 Dec 2026, late), fixed:**
  - **Lights stayed on after closing:** at exit the black frame for the FURY RAM was nearly always dropped by its ~60 fps pacing (the last frame had gone out moments before), and during game mode the RAM and the GPU skipped it on purpose. Plugins had the same pacing problem. `IRgbDriver.ResetThrottle()` (new, default no-op) is now called for every device before the exit/sleep blackout. FURY RAM, the GPU, IT57xx and plugins then send it at once, also in game mode.
  - **Updater:** answering "no" to "Check for updates now" in Auto mode installed the update anyway a second later (the release stayed queued). A declined release is no longer installed by itself until GlowForge restarts.
  - **FanControl** is no longer closed when GlowForge isn't driving any fan (see above). GlowForge's own fan control already steps aside while FanControl runs.
  - Smaller: a plugin frame that failed is retried instead of being taken as shown; the Chroma scan looks at the USB list once instead of twice; the OpenRGB server describes a device from one copy of its LED list; the League of Legends check releases its process handles at once.
  - Reviewed, nothing broken found: the RAM/IT5711/fan-guard/updater/Screen Ambience changes from today (one release, v2026.12.21.6, checked: its exe carries version 2026.12.21.6 and the release lists a sha256, so the updater accepts it), audio capture and beat detection, Raw Input key hook, automation rules, CS2/Dota/League game input, the OpenRGB server packet layout, plugins sandbox, config loading.
- **Lian Li USB devices in general:** GlowForge has no Lian Li lighting driver; the UNI hub driver only does fan speeds and is off by default. Each scan now writes every Lian Li USB device (VID `0CF2`) to `devices.log`, and `--probe` lists HID devices from Lian Li (`0CF2`), Nuvoton (`0416`) and NZXT (`1E71`) too. **Next:** get the model and the probe line from the user, then write a driver for it.


---

## 1. Rules (also in `CLAUDE.md`)

- **Follow the starter prompts in full.** Do every step a starter prompt below lists, and use every skill or command it names:
  - **frontend-design** and **`/ui-design-review:review`** for UI work;
  - **deep-research** for research.

  If one isn't loaded, say so and get it installed. A plugin installed mid-session only loads in a **new** session. Never quietly skip it.
- **Never send 0xAA to the GPU RGB chip.** It writes to the card's flash.
- **Close or restart GlowForge yourself**, without asking the user: `GlowForge.exe --exit`. It shuts down cleanly (fans back to BIOS, lights off) and also works on the admin copy. Use `Stop-Process` only if `--exit` fails.
- **Before testing on real hardware**, make sure SignalRGB, iCUE, RGB Fusion and OpenRGB are closed.
- **Don't break other features.** Check every UI change with a screenshot.
- **Keep answers short.** The user is impatient and wants things done, not asked about. They get angry when steps are skipped, or when they're asked to do something Claude can do itself.
- **Copy no OpenRGB code** (it is GPL). Protocol facts only.
- **Don't use WinRing0** (Defender flags it) or LHM's "HAWK" driver.

---

## 2. Setup for a new account

**Requirements:**
- Windows 11, the .NET 10 SDK, and Claude Code (CLI or desktop app).
- The project is at `C:\Games\Claude code\glowforge` on the user's PC. It is on GitHub at `Codingchancer/glowforge` (branch `main`); cloud sessions work on a `claude/...` branch and merge through pull requests. A cloud session can compile with `dotnet build -p:EnableWindowsTargeting=true` on Linux (only the last step, copying the fan guard exe, fails there), but can't run the app or the tests.

**Plugins to install first** (desktop app: Settings → Plugins; CLI: `/plugin`). Then start a **new** session so they load.

On this PC both are installed (20 Dec 2026): frontend-design 1.1.1 locally from the `claude-plugins-official` marketplace (`claude plugin install frontend-design@claude-plugins-official`), and UI Design Review on the claude.ai account. UI Design Review isn't in that marketplace: add it from the claude.ai plugin directory (Claude can show an install card, the user clicks it). Its commands may be listed under the plugin's id, e.g. `3d633e8a-5eb0-4e7e-a7cc-826df3151b9c:review`.

| Plugin | Used for |
|---|---|
| **frontend-design** (Anthropic) | Design plan and visual direction for any UI work |
| **UI Design Review** (UXKIN) | `/ui-design-review:review` on screenshots after UI work |
| **Design** (Anthropic) | Optional critique and accessibility review |

The **deep-research** skill is built into Claude. It produced everything in `reports/`.

**Memory from the old account**, which the new one won't have:
- Close GlowForge with `--exit` before rebuilds. Never ask the user to exit it from the tray.
- Fan control needs admin, the SignalRGB service off, and PawnIO installed by its official installer (section 5).
- Always use the skills this file names, and never skip a listed step.

**Tools that worked here:**
- Bash and PowerShell.
- computer-use, to take screenshots of the non-admin window (`app_screenshot`) and drive it (`app_click` by `element_index`; the sidebar and player buttons are accessible buttons).
- Subagents, for deep-research.
- Separate sessions for big phases (Phase 1 ran in its own session in this folder, so a plugin installed mid-session could load).
- **Admin steps without asking the user to do them:** run a script with `Start-Process powershell -Verb RunAs`. The user only approves one UAC prompt. The fan test (`tools/fantest.ps1`) was run this way.

**Test scripts in `tools/`** (all work on a copy of `bin\Release\…` in a scratch folder, never on the real settings; close GlowForge first):

| Script | What it measures |
|---|---|
| `measure.ps1 -SrcBin <bin> -Work <new folder> -Out <json>` | CPU, private/working memory, handles, and device packets per second (process I/O counters: keyboard = `WriteFile`, 12 per frame; IT5702 = `DeviceIoControl`) in 4 scenarios: tray/window × static colour/rainbow + ripple. 10 s warm-up, 30 s each. |
| `fantest.ps1 -Dir <copy> -Log <file>` | Needs admin. Speeds up System Fan #1 to 85%, kills GlowForge 4 ways and checks that the fan chip's registers (`--probe --fans`) match the BIOS values again. |
| `wake.ps1 -Dir <copy>` | Idle scene sends 0 packets; a key press (F24) wakes it within ~2 ms; it goes quiet again after the ripple. |
| `shot.ps1 -Page <name> [-Click <button>] [-Window <title>] -Out <png>` | Screenshots without computer-use grants: presses a button through its accessibility action and captures with PrintWindow. Run it from a job with a timeout when it opens a dialog; dialogs may take a few seconds to appear. Works only on a non-admin copy. |

**Admin windows can't be captured.** A non-admin tool can't screenshot or click an **elevated** GlowForge window (Windows UIPI). For your own screenshots, start a non-admin copy. For admin-only screens such as the fan cards, ask the user for a screenshot.

---

## 3. Build, run, command line

```powershell
cd "C:\Games\Claude code\glowforge"
bin\Release\net10.0-windows10.0.22621.0\GlowForge.exe --exit   # close the running copy first; the exe is locked otherwise
dotnet build -c Release
bin\Release\net10.0-windows10.0.22621.0\GlowForge.exe
```

| Flag | What it does |
|---|---|
| `--exit` | Closes a running copy cleanly. It posts a registered window message, which UIPI lets through, so it reaches the admin copy too. |
| `--minimized` | Starts in the tray. |
| `--elevated-restart` | Used by "Restart as administrator". Waits up to 10 s for the old copy to release the single-instance mutex. |
| `--probe` | Read-only and safe. Lists HID devices and the GPU's PCI IDs in `probe.txt`. |
| `--probe --gpu` | Also tests the GPU RGB handshake. |
| `--probe --fans` | Needs admin. Read-only: fan speeds and the fan chip's raw control registers. |
| `--fan-guard`, `--fan-guard-launch` | Internal: used by `GlowForgeFanGuard.exe` (see fan control). |
| `--mcp` | MCP server over stdio for AI assistants; forwards to the running app's local API (Settings › Local API must be on). |
| (crash.log) | Unhandled exceptions, also from background threads, are appended to `crash.log` next to the exe. |
| `--probe --gpu-scan` | Reads 0x71 on I2C ports 0–3, and sends the 0xAB handshake only where a read worked (never 0xAA). |

**Files and fallback:**
- Settings are in `glowforge.json` next to the exe; fan diagnostics are in `fans.log` next to the exe.
- If no supported device is found, demo devices appear, so the UI works on any PC.

**Start with Windows** is in the Settings menu.
- As admin, it registers a scheduled task named `GlowForge`: highest privileges, runs at logon after a 10 s delay, no 3-day time limit, runs on battery.
- Without admin, it falls back to the HKCU Run key.
- **The task is registered on this PC now** and points at `bin\Release\…\GlowForge.exe`. Keep building to that path, or tick the option again.

---

## 4. Target hardware (this PC)

| Part | Details | Code |
|---|---|---|
| Motherboard | Gigabyte B550 GAMING X V2. RGB chip ITE IT5702 (USB `048D:5702`). Super I/O **ITE IT8688E** | `Drivers/GigabyteFusion2.cs`, `Engine/Fans.cs` |
| D_LED1 | Phanteks XT Pro Ultra: 4 × M25-140 fans, 12 LEDs each, chained = **48** | |
| D_LED2 | Thermalright Peerless Assassin 120 SE ARGB: 2 fans on a splitter (mirrored) = **8** | |
| Fan headers | CPU Fan ~1140 RPM (the cooler); System Fan #1 ~680 and #3 ~690 (case fans); System Fan #2 and CPU Optional at 0 RPM (empty) | |
| Keyboard | Corsair K70 RGB MK.2 (`1B1C:1B49`) | `Drivers/CorsairK70.cs` |
| GPU | Gigabyte RTX 4070 SUPER Aero OC (`10DE:2783`, subsystem `1458:4139`). RGB over NVAPI I2C at 0x71 | `Drivers/GigabyteGpu.cs` |
| Logitech G | Through Windows Dynamic Lighting (none found yet) | `Drivers/LampArrayDriver.cs` |
| CPU | Ryzen 7 5700X3D | |

On another PC, run `--probe` first and add drivers for what it lists.

**Second PC: the user's brother's (it must work there too).** Reported 21 Dec 2026; what works on it is not yet known except the items below.

| Part | Details | Code |
|---|---|---|
| Windows | 11 Pro 10.0.26300 | |
| Motherboard | Gigabyte B850 GAMING WIFI6, BIOS F8. RGB chip ITE `048D:5711` | `Drivers/GigabyteFusion2.cs` (5711 is in its list) |
| ARGB | 3 ARGB headers (D_LED1–3) and 1 12 V RGB header. 6 unbranded ARGB fans (Temu); which header and how many LEDs unknown (use Settings › Test ARGB headers, then Devices › Count) | D_LED3 since 21 Dec |
| CPU / cooler | Ryzen 7 7800X3D; Arctic 360 mm AIO, **no RGB** | |
| GPU | ASUS RTX 5070 (`10DE:2F04`, subsystem `1043:89E6`), **no RGB**; the Gigabyte GPU driver leaves it alone | |
| RAM | Kingston FURY `KF556C40…` 32 GB, 1 stick, lit | `Drivers/FuryRam.cs` |
| Case | **Lian Li O11 Dynamic Razer Edition**: a Razer USB device `1532:0F13`, lit by Razer Synapse | `Drivers/Chroma.cs` (Chroma Link, on by itself) |
| Keyboard | SteelSeries Apex Pro TKL `1038:1614` | `Drivers/SteelSeries.cs` (GG) |
| Mouse | Razer Viper V3 Pro `1532:00C1` (no RGB) | |
| Headset | Logitech PRO X 2 LIGHTSPEED `046D:0AF7` | `Engine/Headset.cs` |
| Software | Synapse 4, SteelSeries GG, G HUB running; **SignalRGB running** (per-user install) and FanControl installed; PawnIO installed and running | |

---

## 5. What works (status 20 Dec 2026)

### Lighting

Confirmed on the real hardware: the board, both ARGB headers, the keyboard and key ripples. The GPU worked earlier (see open problem 1).

| What | Rate |
|---|---|
| Effects | ~60 FPS |
| Keyboard | ~60 updates/s at ~11.7 ms |
| Board + fans | ~59 updates/s at ~16 ms |

- The board + fans rate needs the real LED counts, 48 + 8, set in Settings → ARGB LED counts.
- The IT5702 takes ~4 ms per 64-byte packet and fits 19 LEDs per packet. SignalRGB sends the same packets.
- One sender thread per driver. It sends only when the colours changed.
- Frames are paced by a high-resolution waitable timer (`FrameClock`), not `timeBeginPeriod`.
- **Idle mode:** when every layer reports `Effect.Still`, the engine drops to 4 frames/s. Anything that changes what the user sees must call `eng.Touch()` (`MarkDirty` already does) so it shows at once. A new effect that can stand still should override `Still`.
- The window repaints only when `FrameVersion` changed.

**Phase 0 numbers** (20 Dec 2026, 30 s each, % of the whole CPU, 16 threads):

| Scenario | CPU before | CPU after | Private MB before → after | Keyboard updates/s before → after |
|---|---|---|---|---|
| Tray, static colour | 0.081 | 0.029 | 22 → 22 | 0 → 0 |
| Tray, rainbow + ripple | 0.270 | 0.208 | 31 → 28 | 59 → 60 |
| Window open, static colour | 0.807 | 0.042 | 59 → 23 | 0 → 0 |
| Window open, rainbow + ripple | 0.836 | 0.921 | 64 → 68 | 43 → 60 |

- The lights go off on sleep, and every device is set up again on wake.
- A device that keeps failing is reported and rescanned.
- Pause really pauses.

### Fan control

Confirmed on the real PC. LibreHardwareMonitorLib 0.9.6 with PawnIO finds the IT8688E and its 5 headers, each with RPM and control. GPU fans are left alone.

**Each header gets a card with:**
- a mode: BIOS curve, Fixed speed, or Temperature curve (CPU, GPU, hottest of both, or any sensor);
- a "Never below" %;
- a curve graph;
- a 3 s spin test.

All headers start on **BIOS curve**, and the user hasn't set any custom modes yet.

**Requirements.** The Cooling page stays empty unless all three hold. If it's empty, read `fans.log` first.
1. GlowForge runs **as admin**.
2. The SignalRGB service is stopped. Its real name is `SignalRgb.Service`. The user set it to **Disabled**, but a SignalRGB update may turn it back on.
3. PawnIO is installed with **its official installer**: `winget install --id namazso.PawnIO -e` (done; version 2.2.0). LHM only uses PawnIO when `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO` exists. A PawnIO driver that another app put in the driver store isn't enough.

**Safety layer:**
- Speed never goes below 20%.
- A curve whose sensor is lost for 5 s goes to 100%.
- Curves only lower the speed after a 3 °C drop.
- Any LHM error hands every fan back to the BIOS and stops control until the user changes a fan setting, the PC wakes, or GlowForge restarts.
- The BIOS gets the fans back on exit, logoff and shutdown, unhandled exceptions (`EmergencyStop`) and sleep. Settings are re-applied after wake.
- **Fan guard:** if GlowForge is hard-killed, `GlowForgeFanGuard.exe` gives the fans back to the BIOS (0.2–0.3 s in tests).
  - It only runs while GlowForge controls at least one header.
  - LHM can only restore registers saved in its own process, so the saved values are kept in `fans.restore.json` next to the exe (found by reflection in LHM 0.9.6; check `FanGuard.cs` when updating LHM).
  - If the guard is killed too, the next GlowForge start as admin restores them.
  - Tested on the real chip: kill by name, kill process tree, clean exit, both killed. It doesn't cover GlowForge hanging without ending.
- Control is refused while SignalRGB (or its service), FanControl, Gigabyte Control Center or SIV is running.
- Discovery retries every 10 s while it finds nothing.

### Phase 2 cooling (20 Dec 2026, `bf7a6d8`)

- **Shared curves** (`Engine/FanCurves.cs`, `AppConfig.Curves`): Graph, Linear, Trigger, Flat, Mix (max/min/average/sum/subtract), Follow another fan; hysteresis up/down from the temperature at the last change, response time, ends react at once, offset. Mixes skip unreadable inputs; nothing readable → the fan goes to 100% after 5 s. Loops are refused in `UI/CurveEditor.cs`.
- **Per fan** (`FanSetting`): mode BIOS / Fixed / Own curve / Shared curve, Never below, ramp StepUp/StepDown %/s, `Cal` (calibration result).
- **Calibration** (`FanService.StepCalibration`, one step a second on the fan thread): 100% → down 5% steps until < max(100 RPM, 5% of max), wait for < 50 RPM, then up until it turns again. Settles on 3 readings within 3% (3–20 s). Aborts at 80 °C or +10 °C, cancel, sleep. A fan is never left stopped > ~10 s. Detects empty headers and fans that don't follow the % (DC/PWM). Floor = max(20, Never below, stop + 5). Kick to start + 5% for a stopped fan; 100% if it doesn't turn in 5 s. **Not yet tried on the real fans.**
- **Monitoring page** (`UI/MonitoringPage.cs`): all LHM sensors by hardware, 5-minute trace (`SensorHistory`, 1/s), low/high, pin (`AppConfig.Pinned`), filter, folds for numbered series. Without admin a monitor-only LHM (CPU, GPU, memory) is read only while Cooling or Monitoring is open (`FanService.Watching`).
- Report: `reports/Fan calibration and curve mixing.md` (its "copy/change/avoid" table is done except RPM mode and avoid-points).

### UI

Redesigned and reviewed.

**Look:**
- Navy theme with a dark title bar.
- Rounded cards, flat sliders and themed list selection.
- The UI stays monochrome navy so the LEDs are the only saturated colour.
- Labels are in sentence case, never ALL CAPS.

**Layout:**
- A left icon sidebar: Lighting, Effects, Devices, Cooling, and the Settings menu.
- A profile bar.
- A bottom player bar:
  - the profile name;
  - a one-line status, with per-device rates in its tooltip;
  - previous, pause and next profile;
  - brightness;
  - a live strip of the real LED colours.

**Accessibility:** the owner-drawn buttons work with the keyboard and with screen readers (`ClickableAccessible`).

**How it was made:** built with frontend-design. `/ui-design-review:review` was then run and its top 4 findings were fixed. In Phase 1 every new page (Effects, Devices, layout editor) went through the same steps: frontend-design, screenshot, UI review, top findings fixed, then tried on the real devices.

---

## 6. Code map (~19,000 lines; files added after 20 Dec are listed in section 0)

```
Program.cs              flags (--probe, --exit, --elevated-restart, --minimized), single-instance mutex, crash hooks -> FanService.EmergencyStop + crash.log
Engine/
  Canvas.cs             160x100 RGBA canvas, bilinear sampling
  Effects.cs            19 effects (Solid, Rainbow, Plasma, Fire, Spectrum, Screen, Ripple, KeyGlow, System...)
  Params.cs             effect settings (float/colour/bool/choice)
  Devices.cs            RgbDevice + layout (position, rotation, shape, Label, fixed Color), LED positions, DisplayName/Summary
  Profiles.cs           Layer, Profile (auto-switch per app), LedZone, AppConfig (glowforge.json; Fans, Favourites, Zones)
  Inputs.cs             audio (WASAPI loopback + FFT), screen capture (GDI StretchBlt), NVML sensors, keyboard hook
  LightEngine.cs        render loop with idle mode, layers + blend modes, device colours, zones, Identify, a sender thread per driver, Sleep/Wake, DeviceFailed rescan
  FrameClock.cs         frame pacing (high-resolution waitable timer) and idle wait
  SelfUsage.cs          GlowForge's own CPU and memory, shown in the status tooltip
  FanGuard.cs           second process that restores the BIOS fan registers after a hard kill
  Fans.cs               FanService: LHM Computer, header discovery, modes, safety layer, fans.log
Drivers/
  Driver.cs             IRgbDriver: Detect, bool Send (throws IOException on device failure), Flush
  Hid.cs                SetupAPI enumeration, overlapped HID I/O
  GigabyteFusion2.cs    IT5702: feature report 0xCC; per-LED 0x58/0x59 (19 LEDs/packet), 0x34 LED-count class, 0x32 effect off, 0x20/0x28 onboard zones
  CorsairK70.cs         65-byte output reports, 3 colour planes, commit 07 28; 07 04 01 hands control back
  GigabyteGpu.cs        NVAPI I2C 0x71, 1 colour, 4-byte writes, 12 ms throttle (62/s measured OK), NEVER 0xAA
  LampArrayDriver.cs    Windows.Devices.Lights.LampArray
  Probe.cs              --probe / --gpu / --gpu-scan
OpenRgb/OrgbClient.cs   optional OpenRGB SDK client (off by default)
UI/
  MainForm.cs           shell: sidebar (Lighting, Effects, Devices, Cooling), lighting page, zones list, player bar, menus, hotkeys, power events
  Widgets.cs            Pressable base, FlatBtn, Check, Picker, Field, Stack, ScrollPanel, RowList, Dialog (all themed, keyboard and screen-reader ready)
  Controls.cs           RoundPanel, NavButton, PillButton, Slider (PlayerBar.cs: the self-drawn player bar)
  Theme.cs              palette, fonts, Round(), dark tooltips and menus, DarkTitle (DWM attributes 20/33/34/35/36)
  CanvasView.cs         layout canvas: move/resize devices, box-pick LEDs, keys (arrows/WASD, Q/E, I, Esc, Ctrl+Z), labels
  LayoutEditor.cs       SelectionBar under the canvas (colour, save as zone, identify, clear)
  EffectsPage.cs        Effects grid with live LED-dot previews, chips, search, favourites
  DevicesPage.cs        device rows: live LEDs, on/off, colour in 2 clicks, name, brightness, Identify, ARGB LED count
  ParamPanel.cs         effect settings
  CoolingPanel.cs       fan cards and curve graph
  Startup.cs            "Start with Windows" scheduled task
reports/                3 research reports (read the deep dive first)
research_notes/         the notes behind them
```

Hotkeys: Ctrl+Alt+P next profile, Ctrl+Alt+L pause, Ctrl+Alt+PgUp/PgDn brightness.

---

**21 Dec 2026 additions (not tried on real hardware where noted):**
- Canvas: snapping with guides (Alt = off), Ctrl+Y redo, Ctrl+wheel zoom to 400%, middle-drag pan (`b2ca25d`).
- Installer: `tools\publish.ps1 -Setup` makes a single-file self-installing exe (`UI/Installer.cs`, `0f77f17`). Tested in a sandbox with `GLOWFORGE_INSTALL_DIR`; the elevated PawnIO + startup-task step was not run. Since the flaw fixes below it installs to `Program Files\GlowForge` with one UAC prompt.
- Philips Hue (`Drivers/Hue.cs`, REST v1, ~10 commands/s) and Razer Chroma (`Drivers/Chroma.cs`, Chroma SDK REST on port 54235): tested only against fake servers; no Hue bridge or Razer device here.
- Code review fixes (21 Dec, `tests/RegressionTests.cs`): switched-off devices go dark, the paused engine idles, all Hue lamps go off on exit, headset unplug, audio follows the default output, null-safe profile import, playlist follows renames, capped logs, a second start shows the window in the tray. `fantest.ps1` passed all 4 cases afterwards.
- Security: no-prompt admin tasks are only created for a copy under Program Files (`Startup.Protected`), since any program could replace an exe in a user-writable folder. Existing tasks are left alone, so this PC's two tasks still point at `bin\Release` until GlowForge is installed with the new setup.
- Not tried: the elevated install into Program Files, real Hue lamps, a headset unplug, switching the audio output.

**GPU chip "didn't answer (NVAPI status -1)": likely cause found 21 Dec.** SignalRGB's plugin for this exact card
(10DE:2783, 1458:4139, address 0x71) uses the first-generation Gigabyte "Vision" protocol: one colour for the whole
card, 4-byte writes only (mode `88 01 05 63`, colour `40 R G B`); its comment says a wrong write length soft-locks the
GPU. GlowForge used to send 8-byte multi-zone packets, which matches "found at boot, gone later". Fixed in
`Drivers/GigabyteGpu.cs`; the chip needs one real power-off (not a Fast Startup shutdown) to unlock, then retest.

## 7. Open problems and known gaps

1. **The GPU RGB chip isn't answering.** After several force-kills, NVAPI returned -1 on every read and write. A full shutdown with the power off for ~10 s should reset it. Checked on 20 Dec 2026: still -1 on every port, but the PC hadn't been powered off since 19 Dec. Run `--probe --gpu-scan` and confirm before you touch `GigabyteGpu.cs`. 21 Dec: it answered after a normal cold boot, then dropped during the day. GlowForge now logs scans to `devices.log` and retries a missing GPU every 30 s (handshake only), rescanning when it answers.
2. ~~The fan guard doesn't cover a hung GlowForge~~ Done 21 Dec 2026: the fan thread beats a shared-memory heartbeat (`GlowForge_FanHeartbeat`); after 20 s of silence the guard hands the fans to the BIOS and sets a flag, and a copy that recovers re-saves the restore file before taking them back. Tested with a fake hung process.
3. **Still to do from Phase 0:** the A/B benchmark against SignalRGB, the 24–72 h memory run and in-game 1% lows.
4. ~~There is no fan calibration~~ Done in Phase 2 and run on the real fans (see the top of this file).
5. **UI review leftovers: fixed in Phase 1 (20 Dec 2026).** Themed scroller (`ScrollPanel`) in Effect settings, short device names (`RgbDevice.DisplayName`) with the full name in a tooltip, themed `Picker`/`FlatBtn`/`Field`/`Check`/`RowList` instead of native controls, Delete in rose and set apart, a composited page switch (no flash), canvas labels that never overlap. Checked by hand: Tab order (sidebar, profile bar, devices, canvas, layers, player bar), the Settings and tray menus, and all four hotkeys.
6. ~~Not built yet: an installer~~ Done 21 Dec 2026: `tools\publish.ps1 -Setup` (see section 0).
7. **Phase 1 follow-ups:** snapping and Ctrl+Y redo on the canvas; zones are global (not per profile); a box pick can't remove single LEDs (Ctrl-drag only adds); Identify while lighting is paused only shows a status note; the canvas has no zoom for very dense keyboards.
8. **Testing tip:** a click sent through accessibility (computer-use `app_click`) that throws never reaches `Application.ThreadException`, so it shows no crash dialog. If a page looks half-drawn after such a click, look for an exception in that page's `VisibleChanged`/`OnLayout`.
9. **Engine upgrades from the research:**
   - Screen capture uses GDI `StretchBlt`. Move it to Windows.Graphics.Capture with GPU downscaling.
   - ~~Key effects use `WH_KEYBOARD_LL`~~ Done 21 Dec 2026: Raw Input on its own thread, the hook is the fallback.

---

## 8. Roadmap (from `reports/SignalRGB deep dive for GlowForge.md`)

- **Phase 0, measure and harden** (the watchdog, change-only sending and frame pacing are done, `734ccaf`):
  - An A/B benchmark against SignalRGB on this PC: idle CPU, RAM over 24–72 h, 1% lows in games, HID packets per second.
- **Phase 1, UI shell:**
  - An Effects grid with live mini-previews. **Done 20 Dec 2026** (`UI/EffectsPage.cs`, sidebar "Effects"): 19 cards drawn as a 20×12 LED-dot mosaic, each with its own Effect instance and fake audio/key/screen/sensor input. Click plays the effect alone in the active profile (Undo bar for 10 s); overlays (`Effect.Overlay`: Reactive, Sweep, Audio Spectrum, Audio Pulse) are marked "On top" and are added as a layer instead. Category chips, search, favourites (`AppConfig.Favourites`; star on hover, F key, right-click menu). The 66 ms preview timer runs only while the page is visible and the window isn't minimized, steps only the cards in view, and stops animating with Windows animations turned off. CPU: Lighting page 0.82–0.84% before and after; Effects page 1.30% (15 previews in view).
  - A Devices page. **Done 20 Dec 2026** (`UI/DevicesPage.cs`, sidebar "Devices"): a row per device with an on/off switch, its live LEDs (repainted only when `FrameVersion` changes, only rows in view, only while the page shows), and a colour of its own in 2 clicks (Effect, 9 LED colours, Other via the colour dialog; saved as `DeviceLayout.Color`, applied in `LightEngine.Render`). The chevron opens name (`Layout.Label`, saved as you type), brightness, Identify (`LightEngine.Identify`: white breathing for 3.2 s, the rest dimmed) and, for D_LED1/D_LED2, the LED count (`cfg.ArgbLeds`, then a rescan). Header: Find my LEDs (`TestHeaders`) and Rescan. CPU with the page open: 0.49% (Lighting: 0.79%).
  - A layout editor that shows real LED dots, with box-select for zones and identify/pulse. **Done 20 Dec 2026** (`UI/CanvasView.cs`, `UI/LayoutEditor.cs`): drag across empty canvas (or Shift/Ctrl/Alt-drag) to pick LEDs; the bar under the canvas colours them (that makes a zone), saves/renames the zone, identifies them (they breathe white, the rest dims) or clears. Zones (`AppConfig.Zones`) sit on the left card with a colour dot, on/off and a right-click menu, and are applied after the effect in `Render`. Right-click a device: identify, pick all its LEDs, turn 90°, turn off, undo. Keys: arrows/WASD nudge (Shift ×5), Q/E turn, I, Esc, Ctrl+Z.
  - **Phase 1 idle CPU** (30 s, `Off` profile = static colour): window 0.020% (Phase 0: 0.042%), tray 0.016% (Phase 0: 0.029%). Effects previews and Devices strips stop when their page is hidden.
  - Per-device colour in 2 clicks. **Done** (Devices page).
  - The review leftovers from section 7. **Done** (`d9e8159`).
- **Phase 2, cooling: done** (`bf7a6d8`, see section 5). Left: fantest as admin, calibration on the real fans, RPM mode and avoid-points.
- **Phase 3, automation: done** (`986bc18`). `Engine/Automation.cs` (rules: app in front/running, full-screen, away, locked, time+days, battery, temperature → profile / brightness / lights off; first match per action wins; holds while true), `UI/AutomationPage.cs` (page + `RuleEditor`), `AppConfig.Rules`/`Playlist`, `LightEngine.BrightnessOverride`. `MainForm.Automate()` runs once a second: rules → per-profile app list → playlist → manual pick. Checked with test rules in a scratch copy (brightness rule on, "on now", 40%* in the player bar).
- **Phase 4, inputs: done.**
  - Screen: **DXGI Desktop Duplication** (`Engine/ScreenCapture.cs`, Vortice.Direct3D11, MIT) with GPU mip downscaling, GDI fallback (`d89f558`). Chosen over Windows.Graphics.Capture: no capture border, no WinRT interop for whole-monitor capture. ~24 ms per grab here.
  - Beat detection (`41f56f6`): bass spectral flux + adaptive threshold + BPM (`AudioState.Beat/Beats/Bpm`); Audio Pulse "Flash on beats". Offline test: 90/120/140 BPM → 89.4/120.0/142.2.
  - Game events (`624f9e4`, `301ac63`): `Engine/Games.cs` — CS2 and Dota 2 GSI on 127.0.0.1:3127 (token `glowforge`), LoL Live Client polled while League runs; Game Events effect (Game tab); Settings › "Set up CS2 and Dota 2" writes the cfg files (Dota needs `-gamestateintegration`). **Not tried in a real match.**
  - Chroma research: `reports/Razer Chroma emulation feasibility.md`. Recommended next: Chroma via RazerSdkReader (MIT, shared memory, needs Razer's Chroma SDK Core; test first that it works without Synapse 4), then a Logitech LIGHTSYNC shim (registry `ServerBinary` redirect + named pipe; native x86/x64 DLL), then screen-reading HUD presets (Valorant), GameSense last.
- **Phase 5, connect:**
  - **Local REST API and MCP: done** (`a1276bf`). `Engine/Api.cs`: http://localhost:47330/api/v1 (state, sensors, fans; POST profile, profile/next, brightness, pause), off by default, Bearer token `ApiToken` in glowforge.json, requests with an Origin header refused. `Engine/Mcp.cs`: `GlowForge.exe --mcp`. Fan control added 21 Dec 2026 at the user's request: `POST /api/v1/fan` {fan, mode fixed|curve|shared|bios, percent, curve} and the MCP tool `set_fan` (admin only; goes through `IApiHost.SetFan`, saved like a Cooling-page change). A fixed speed keeps the fan's floor (HardMin, Min, calibration) and goes to 100% while the CPU or GPU is at 85 °C or more (`FanService.FixedHotTemp`, 5 °C hysteresis, also for Fixed set in the UI). Tested on System Fan #1: fixed 50% (650 → 798 RPM), 0% clamped to the floor, back to BIOS.
  - **WLED: done** (`301ac63`, `Drivers/Wled.cs`): Settings › WLED devices; DDP over UDP 4048. Tried only against a fake controller (`scratchpad/fakewled.py` pattern: HTTP /json/info + UDP listener).
  - **OpenRGB SDK server: done** (`e581083`, `Engine/OrgbServer.cs`): Settings › Share devices with OpenRGB apps, 127.0.0.1:6742, protocol 0–4; client colours go to `RgbDevice.External` until it disconnects. Refuses the port GlowForge itself uses as an OpenRGB client. Tested with GlowForge's own `OrgbClient`, not yet with Artemis.
  - **E1.31: done** (`1fb6694`, `Drivers/E131.cs`): Settings › E1.31 devices, `host:universe:LEDs`, 170 LEDs per universe. Tested against a fake receiver.
  - Left: Hue (needs the user to press the bridge button; Entertainment API needs DTLS), LampArray ambient role (needs package identity, see the Chroma report).
- **Phase 6, ship:**
  - **Profile files: done** (`bdd864b`): Share button in the profile bar → save/add `.glowforge-profile` (layers + effect settings, no app list); unknown effects are left out with a note.
  - Optional HTML effects (WebView2, opt-in, loaded only when used).
  - **Settings migration and rollback: done** (`9aab3bb`): `AppConfig.CurrentVersion` 2; an unreadable glowforge.json is kept as `glowforge.broken-*.json` and the newest good backup is used (tray balloon); `backups\` daily + before each migration, 14 kept; Settings › Restore settings from a backup (via `glowforge.restore.json` + restart).
  - **Release zip: done** (`abe5376`): `tools\publish.ps1` → `dist\GlowForge-<date>.zip` (framework-dependent ~9 MB, `-SelfContained` option), includes GlowForgeFanGuard.exe (the csproj copied it on build only before).
  - An installer: **done** 21 Dec 2026 (`UI/Installer.cs`, `tools\publish.ps1 -Setup`, its own single-file setup, no Inno/WiX). MSIX would still be needed for package identity (LampArray ambient role).

**Why users would switch:**
- Fan control and monitoring are free.
- No account and no ads.
- Tiny RAM use and near-zero idle CPU.
- Fans that never get stuck.
- Lights off on sleep.
- Editing in one workspace.

---

## 9. Starter prompts for the new account

Phase 2 (next):

> Read HANDOFF.md and `reports/SignalRGB deep dive for GlowForge.md`. Do Phase 2: FanControl-style curves, fan calibration and a Monitoring page. Use deep-research first on how FanControl calibrates fans and mixes curves, frontend-design for the UI, and /ui-design-review:review on each page. Keep the fan safety layer and fan guard working; rerun `tools/fantest.ps1` (one UAC prompt) after changing `Engine/Fans.cs`. Close GlowForge with --exit yourself, build it, run it, and show me screenshots.

Phase 0 leftovers:

> Read HANDOFF.md. Do the A/B benchmark against SignalRGB from section 8: idle CPU, RAM over 24 h, HID packets per second, using `tools/measure.ps1`. SignalRGB must not run at the same time as GlowForge. Save the numbers in `reports/`.

UI work (any phase):

> Use the frontend-design skill and HANDOFF.md sections 5–8 to build <page> in GlowForge's current navy design. Keep all features working. Take a screenshot after each step, run /ui-design-review:review on the result and fix its top findings.

Research:

> Use the deep-research skill on <topic> and save the report in reports/.

# Device plugins

A plugin adds a USB HID lighting device to GlowForge without changing GlowForge. It is one JavaScript file in the
`plugins` folder next to `GlowForge.exe`. GlowForge finds it at the next device scan (Settings › Rescan devices).
Start from [example-plugin.js](example-plugin.js).

Nothing is loaded, not even the JavaScript engine, unless the folder has a `.js` file, so plugins cost nothing when
you have none. A plugin only runs while its device is plugged in.

## What a plugin exports

| Export | Needed | What it is |
|---|---|---|
| `Name` | yes | Device name shown in GlowForge |
| `VendorId` | yes | USB vendor id (number) |
| `ProductIds` | yes | Array of USB product ids |
| `UsagePage`, `Usage` | no | Pick one HID interface of a composite device |
| `Type` | no | `Keyboard`, `Mouse`, `LED Strip`, `Cooler`, `Light`… (the Devices page names) |
| `LedCount` or `Leds` | yes | Number of LEDs, or an array of LED names |
| `Positions` | no | `[[x, y], …]`, one per LED, any units: where the LEDs sit on the layout canvas |
| `FrameRate` | no | Most frames a second, 1–60 (default 30). Unchanged frames are never sent |
| `Initialize()` | no | Called once after the device is opened |
| `Render(colors)` | yes | Called with `[r, g, b, r, g, b, …]` (0–255, brightness applied) when the colours change |
| `Shutdown()` | no | Called when GlowForge stops using the device (exit, sleep, rescan) |

## What a plugin can call

| Call | What it does |
|---|---|
| `device.write(bytes)` | HID output report. `bytes[0]` is the report id (0 if the device has none). Padded or cut to the report size |
| `device.send_report(bytes)` | HID feature report (set) |
| `device.get_report(bytes)` | HID feature report (get): pass the report id in `bytes[0]`, returns the bytes, or `[]` |
| `device.read(length, timeoutMs)` | Reads one input report, or returns `[]` after the timeout (at most 500 ms) |
| `device.pause(ms)` | Waits, at most 100 ms |
| `device.log(text)` | Writes a line to `devices.log` |
| `device.vendorId`, `device.productId` | The matched device's ids |

The names follow SignalRGB's plugin calls, so moving your own plugin over is mostly a matter of the exports above.
Don't copy other people's plugins without their permission: SignalRGB's official plugins have no licence.

## Limits and safety

- A plugin has no file, network or .NET access. It can only talk to the HID interface it was matched to.
- Each plugin gets its own engine with a 32 MB memory cap, a 3-second time cap per call and a recursion cap.
- A plugin whose `Render` throws 10 times in a row is switched off until the next scan; the errors are in `devices.log`.
- GlowForge runs as administrator, so plugins do too. Only put plugins you trust in the folder. In Program Files
  only administrators can add files there.
- Plugins can't use SMBus/I2C (RAM, GPUs, motherboard chips): a wrong write there can damage hardware.

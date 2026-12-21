// Example GlowForge device plugin. Copy it into the "plugins" folder next to GlowForge.exe, change the IDs and the
// packet layout to your device's, and press Settings › Rescan devices. See docs/Plugins.md.
//
// This one drives a made-up USB LED strip with 30 LEDs that takes 65-byte output reports:
//   [report id 0x00, command 0x01, first LED, LED count, R, G, B, R, G, B, …]  (up to 20 LEDs per report)

export const Name = "Example LED strip";
export const VendorId = 0x16C0;          // USB vendor id
export const ProductIds = [0x05DF];      // one or more product ids
export const UsagePage = 0xFF00;         // optional: pick one HID interface of a composite device
export const Type = "LED Strip";         // Keyboard, Mouse, LED Strip, Cooler, Light… (as on the Devices page)
export const LedCount = 30;              // or: export const Leds = ["Logo", "Wheel", …]
export const FrameRate = 30;             // at most 60; frames that don't change are never sent
// optional, any units: where each LED sits, for the layout canvas
export const Positions = Array.from({ length: 30 }, (_, i) => [i, 0]);

export function Initialize() {
  device.log("starting");
  device.write([0x00, 0x05, 0x01]);      // e.g. "software control on"
}

// colors = [r, g, b, r, g, b, …], one triplet per LED, 0–255, brightness already applied
export function Render(colors) {
  for (let first = 0; first < LedCount; first += 20) {
    const count = Math.min(20, LedCount - first);
    const packet = [0x00, 0x01, first, count];
    for (let i = 0; i < count; i++) {
      const at = (first + i) * 3;
      packet.push(colors[at], colors[at + 1], colors[at + 2]);
    }
    device.write(packet);                // padded to the report size for you
  }
}

export function Shutdown() {
  device.write([0x00, 0x05, 0x00]);      // e.g. "back to the device's own effect"
}

# Liquid Dock

A macOS-style "Liquid Glass" dock for Windows 10/11, written in C# / WPF.

- Live blur glass, magnification, running-app indicators and window switching
- Drag-and-drop editing, folders/stacks, clock, battery and Now Playing widgets
- Auto-hide, intellihide, gaming mode, per-monitor positions, presets
- Full Settings window with live preview
- Hides the Windows taskbar while running and restores it on exit (optional)
- Control Center: a glass quick-settings panel opened from its dock icon

## In this fork

Based on [Liquid Dock by mistisz](https://github.com/mistisz/liquid-dock).

- The dock and settings are available in Russian and English.
- A glass Start menu opens beside the dock. It includes app search, pinned apps, recent items, categories and power controls. You can reorder pins by dragging and add local apps.
- Windows 11 pins can be imported on first use through the Windows Start layout export. Later changes to this menu do not modify the system Start menu.
- Use the grid button or **Ctrl+Alt+Space** to open it. In **Settings → Start**, optionally bind it to a tap of **Win**. Windows shortcuts such as **Win+R** continue to work; **Ctrl+Esc** opens the system Start menu.
- Settings → Start also controls size, glass opacity, spacing, visible sections, search scope and animations.
- The dock can retract over maximized windows. Its app menu has a separate, confirmed **End task** action; ordinary **Close** remains available.

The upstream release downloads do not include these fork changes. Build this checkout using the instructions below.


## Control Center

Every control changes the real Windows setting:

- Wi-Fi on/off, network list and joining (with password); Bluetooth on/off and paired devices
- Volume, mute and output device; microphone mute; screen brightness (built-in displays)
- Dark Mode, Keep Awake, Screenshot, Lock, Now Playing, battery
- Focus shows whether Do Not Disturb is on. Windows has no public API to switch it, so a click opens Windows' own switch.

Pick the controls, their order and the panel's look in Settings › Control Center. Click outside the panel or press Esc to close it.

## Build

Needs only the .NET Framework 4.8 that ships with Windows:

```
build.cmd
```

This produces `LiquidDock.exe`.

## Command-line options

- `--selftest` runs the logic tests
- `--livetest` tests the context menu, taskbar handling and Control Center for real (it reads system state and writes back the same values)
- `--render <folder>` draws the dock, Settings and Control Center to PNGs offscreen
- `--quit` closes a running dock cleanly

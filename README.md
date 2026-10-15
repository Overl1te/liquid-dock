# Liquid Dock

A macOS-style "Liquid Glass" dock for Windows 10/11, written in C# / WPF.

- Live blur glass, magnification, running-app indicators and window switching
- Drag-and-drop editing, folders/stacks, clock, battery and Now Playing widgets
- Auto-hide, intellihide, gaming mode, per-monitor positions, presets
- Full Settings window with live preview
- Hides the Windows taskbar while running and restores it on exit (optional)
- Control Center: a glass quick-settings panel opened from its dock icon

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

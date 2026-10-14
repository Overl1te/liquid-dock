# Liquid Dock

A macOS-style "Liquid Glass" dock for Windows 10/11, written in C# / WPF.

- Live blur glass, magnification, running-app indicators and window switching
- Drag-and-drop editing, folders/stacks, clock, battery and Now Playing widgets
- Auto-hide, intellihide, gaming mode, per-monitor positions, presets
- Full Settings window with live preview
- Hides the Windows taskbar while running and restores it on exit (optional)

## Build

Needs only the .NET Framework 4.8 that ships with Windows:

```
build.cmd
```

This produces `LiquidDock.exe`.

## Command-line options

- `--selftest` runs the logic tests
- `--livetest` tests the context menu and taskbar handling for real
- `--quit` closes a running dock cleanly

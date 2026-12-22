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
- Integrated system tray with configurable icon grid, inherited dock appearance, and native application context menus. The native Windows Notification Center remains accessible.
- Faster login startup, improved auto-hide behavior, indexed app search, and window thumbnails.

The upstream release downloads do not include these fork changes. Build this checkout using the instructions below.


## Control Center

Every control changes the real Windows setting:

- Wi-Fi on/off, network list and joining (with password); Bluetooth on/off and paired devices
- Volume, mute and output device; microphone mute; screen brightness (built-in displays)
- Dark Mode, Keep Awake, Screenshot, Lock, Now Playing, battery
- Focus shows whether Do Not Disturb is on. Windows has no public API to switch it, so a click opens Windows' own switch.

Pick the controls, their order and the panel's look in Settings › Control Center. Click outside the panel or press Esc to close it.

## Build

Requires Windows with .NET Framework 4.8, the .NET 8 SDK, and the locked NuGet dependencies for ManagedShell.

```powershell
Push-Location experimental/ManagedNativeTray
dotnet restore --locked-mode
dotnet build -c Release --no-restore
Pop-Location
.\build.cmd
```

This produces the complete runnable package in `dist\LiquidDock`. Keep all DLLs and the configuration file next to `LiquidDock.exe`.

The ordinary build includes an integrated system tray, with real application notification icons and mouse callbacks through [ManagedShell](https://github.com/cairoshell/ManagedShell). Choose its layout and glass appearance in Settings > System tray. The notification bell opens Windows' native Notification Center. If the integrated tray cannot initialize, the native hidden-icons popup remains a fallback.

Settings are retained in `%APPDATA%\LiquidDock`. For a local upgrade, exit the running dock first, then replace the complete program files. The optional logon task uses the existing executable path and runs without elevation.

See [third-party notices](THIRD-PARTY-NOTICES.md) for dependency licenses.

## Command-line options

- `--selftest` runs the logic tests
- `--livetest` tests the context menu, taskbar handling and Control Center for real (it reads system state and writes back the same values)
- `--render <folder>` draws the dock, Settings and Control Center to PNGs offscreen
- `--quit` closes a running dock cleanly

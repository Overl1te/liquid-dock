# Liquid Dock installer

Run `powershell -NoProfile -File installer\build-installer.ps1` after the release has been packaged. It verifies every ZIP payload file, exact EXE SHA-256, and Inno Setup compiler signature. Output: `dist/LiquidDock-Setup-v2.1-overl1te.2.exe` (unsigned installer).

Per-user installation in %LOCALAPPDATA%\Programs\Liquid Dock. No UAC. Optional Start-menu shortcut, current-user logon task and postinstall launch. Updates close the dock via --quit, wait 8 seconds for the mutex, never kill or restart Explorer. Profile %APPDATA%\LiquidDock is not touched by setup or uninstall. Existing autostart is preserved unless explicitly enabled; uninstall removes only matching task/Run entries. Bundled licenses are included.

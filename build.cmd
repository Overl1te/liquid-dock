@echo off
rem Builds the production Liquid Dock package. First restore/build the pinned ManagedShell package project if dependencies are missing.
setlocal
cd /d "%~dp0"
set DEPS=experimental\ManagedNativeTray\bin\Release\net48
set OUT=dist\LiquidDock
if not exist "%DEPS%\ManagedShell.WindowsTray.dll" (
  echo Restore and build experimental\ManagedNativeTray\ManagedNativeTray.csproj first with dotnet build -c Release --locked-mode.
  exit /b 1
)
if not exist "%OUT%" mkdir "%OUT%"
copy /y "%DEPS%\*.dll" "%OUT%\" >nul || exit /b 1
copy /y "%DEPS%\ManagedNativeTray.exe.config" "%OUT%\LiquidDock.exe.config" >nul || exit /b 1
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set WM=%WINDIR%\System32\WinMetadata
"%FW%\csc.exe" -nologo -codepage:65001 -optimize -target:winexe -platform:anycpu -win32icon:dock.ico -win32manifest:app.manifest -define:MANAGED_TRAY -out:"%OUT%\LiquidDock.exe" ^
  -resource:src\Styles.xaml,LiquidDock.Styles.xaml ^
  -r:"%FW%\WPF\PresentationFramework.dll" -r:"%FW%\WPF\PresentationCore.dll" -r:"%FW%\WPF\WindowsBase.dll" -r:System.Xaml.dll ^
  -r:"%FW%\WPF\UIAutomationClient.dll" -r:"%FW%\WPF\UIAutomationTypes.dll" ^
  -r:System.Numerics.dll -r:"%FW%\System.Numerics.Vectors.dll" -r:"%FW%\System.Runtime.dll" -r:"%FW%\System.Runtime.WindowsRuntime.dll" ^
  -r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" -r:"%FW%\System.Threading.Tasks.dll" ^
  -r:"%WM%\Windows.UI.winmd" -r:"%WM%\Windows.Foundation.winmd" -r:"%WM%\Windows.Media.winmd" -r:"%WM%\Windows.Storage.winmd" ^
  -r:"%WM%\Windows.Devices.winmd" -r:"%WM%\Windows.Networking.winmd" -r:"%WM%\Windows.Security.winmd" ^
  -r:Microsoft.CSharp.dll -r:System.Core.dll -r:System.Data.dll -r:System.Web.Extensions.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Management.dll ^
  -r:"%DEPS%\ManagedShell.WindowsTray.dll" -r:"%DEPS%\ManagedShell.Common.dll" -r:"%DEPS%\ManagedShell.Interop.dll" ^
  src\*.cs
if errorlevel 1 exit /b 1
echo Built %CD%\%OUT%\LiquidDock.exe

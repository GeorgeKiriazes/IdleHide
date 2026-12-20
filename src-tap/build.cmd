@echo off
rem Builds IdleHideTap.dll (needs the Visual Studio C++ build tools) and IdleHide.exe into the parent folder.
rem Also builds IdleHideGlass.exe (src-glass) and the installer, dist\IdleHideSetup.exe (setup).
rem Quit IdleHide first. "build.cmd exe" rebuilds only the C# parts (IdleHide.exe, IdleHideGuard.exe, the installer), "build.cmd glass" only IdleHideGlass.exe.
rem explorer.exe keeps the DLL loaded: after changing it, bump the version (see IdleHideTap.cpp).
rem WINRT_NO_SOURCE_LOCATION keeps the paths of the build machine out of the files.
setlocal
set VER=v3
set "VS="
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
if not defined VS echo The Visual Studio C++ build tools were not found.& exit /b 1
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul 2>nul || exit /b 1
set SRC=%~dp0
set OUT=%~dp0..
set OBJ=%TEMP%\IdleHideBuild
if not exist "%OBJ%" mkdir "%OBJ%"
cd /d "%OBJ%"

if "%1"=="exe" goto exe
if "%1"=="glass" goto glass
cl /nologo /std:c++20 /EHsc /O2 /MT /W3 /DUNICODE /D_UNICODE /DWINRT_NO_SOURCE_LOCATION "%SRC%IdleHideTap.cpp" /LD /Fe:IdleHideTap.dll /link /DEF:"%SRC%exports.def" windowsapp.lib ole32.lib user32.lib || exit /b 1
rem Clears out older versions; any that explorer still has loaded stay until a later build.
del "%OUT%\IdleHideTap*.dll" 2>nul
copy /y IdleHideTap.dll "%OUT%\IdleHideTap.%VER%.dll" || (echo DLL is in use: bump the version. & exit /b 1)

:glass
cl /nologo /std:c++20 /EHsc /O2 /MT /W3 /DUNICODE /D_UNICODE /DWINRT_NO_SOURCE_LOCATION "%SRC%..\src-glass\IdleHideGlass.cpp" /Fe:IdleHideGlass.exe /link /SUBSYSTEM:WINDOWS windowsapp.lib d3d11.lib dxgi.lib dcomp.lib d3dcompiler.lib user32.lib ole32.lib || exit /b 1
copy /y IdleHideGlass.exe "%OUT%\" >nul || exit /b 1
if "%1"=="glass" echo Built OK.& exit /b 0

:exe
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set MD=%WINDIR%\System32\WinMetadata
rem The winmd files are how C# sees the Windows notification API.
set CSC="%FW%\csc.exe" /nologo /target:winexe /platform:x64 /r:"%MD%\Windows.UI.winmd" /r:"%MD%\Windows.Foundation.winmd" /r:"%MD%\Windows.Data.winmd" /r:"%MD%\Windows.ApplicationModel.winmd" /r:"%FW%\System.Runtime.dll" /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" /r:"%FW%\System.Runtime.WindowsRuntime.dll"
%CSC% /out:IdleHide.exe "%OUT%\IdleHide.cs" "%OUT%\Ui.cs" || exit /b 1
start /wait "" IdleHide.exe --export-icon "%OBJ%\IdleHide.ico"
%CSC% /win32icon:IdleHide.ico /out:IdleHide.exe "%OUT%\IdleHide.cs" "%OUT%\Ui.cs" || exit /b 1
%CSC% /win32icon:IdleHide.ico /main:IdleHide.GuardProgram /out:IdleHideGuard.exe "%OUT%\src-guard\Guard.cs" "%OUT%\IdleHide.cs" "%OUT%\Ui.cs" || exit /b 1
copy /y IdleHideGuard.exe "%OUT%\" >nul || exit /b 1
copy /y IdleHide.ico "%OUT%\" >nul
copy /y IdleHide.exe "%OUT%\" >nul || exit /b 1

rem The installer, with everything above inside it.
copy /b "%OUT%\LICENSE"+"%OUT%\THIRD-PARTY-NOTICES.txt" Licenses.txt >nul || exit /b 1
if not exist "%OUT%\dist" mkdir "%OUT%\dist"
%CSC% /win32icon:IdleHide.ico /main:IdleHide.SetupProgram /out:"%OUT%\dist\IdleHideSetup.exe" /resource:IdleHide.exe,file:IdleHide.exe /resource:IdleHideGuard.exe,file:IdleHideGuard.exe /resource:"%OUT%\IdleHideGlass.exe",file:IdleHideGlass.exe /resource:"%OUT%\IdleHideTap.%VER%.dll",file:IdleHideTap.%VER%.dll /resource:Licenses.txt,file:Licenses.txt "%OUT%\setup\Setup.cs" "%OUT%\IdleHide.cs" "%OUT%\Ui.cs" || exit /b 1
echo Built OK.

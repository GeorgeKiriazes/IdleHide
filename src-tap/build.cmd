@echo off
rem Builds IdleHideTap.dll (needs the Visual Studio C++ build tools) and IdleHide.exe into the parent folder.
rem Also builds IdleHideGlass.exe (src-glass).
rem Quit IdleHide first. "build.cmd exe" rebuilds only IdleHide.exe, "build.cmd glass" only IdleHideGlass.exe.
rem explorer.exe keeps the DLL loaded: after changing it, bump the version (see IdleHideTap.cpp).
setlocal
set VER=v2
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
cl /nologo /std:c++20 /EHsc /O2 /MT /W3 /DUNICODE /D_UNICODE "%SRC%IdleHideTap.cpp" /LD /Fe:IdleHideTap.dll /link /DEF:"%SRC%exports.def" windowsapp.lib ole32.lib user32.lib || exit /b 1
rem Clears out older versions; any that explorer still has loaded stay until a later build.
del "%OUT%\IdleHideTap*.dll" 2>nul
copy /y IdleHideTap.dll "%OUT%\IdleHideTap.%VER%.dll" || (echo DLL is in use: bump the version. & exit /b 1)

:glass
cl /nologo /std:c++20 /EHsc /O2 /MT /W3 /DUNICODE /D_UNICODE "%SRC%..\src-glass\IdleHideGlass.cpp" /Fe:IdleHideGlass.exe /link /SUBSYSTEM:WINDOWS windowsapp.lib d3d11.lib dxgi.lib dcomp.lib d3dcompiler.lib user32.lib ole32.lib || exit /b 1
copy /y IdleHideGlass.exe "%OUT%\" >nul || exit /b 1
if "%1"=="glass" echo Built OK.& exit /b 0

:exe
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /out:IdleHide.exe "%OUT%\IdleHide.cs" || exit /b 1
start /wait "" IdleHide.exe --export-icon "%OBJ%\IdleHide.ico"
"%CSC%" /nologo /target:winexe /win32icon:IdleHide.ico /out:IdleHide.exe "%OUT%\IdleHide.cs" || exit /b 1
copy /y IdleHide.ico "%OUT%\" >nul
copy /y IdleHide.exe "%OUT%\" >nul || exit /b 1
echo Built OK.

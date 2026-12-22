@echo off
setlocal EnableExtensions
cd /d "%~dp0"
title Building Spotify Launcher
echo.
echo   ===========================================
echo    Spotify Launcher 3 : building SpotifyLauncher.exe
echo   ===========================================
echo.

rem ---------------------------------------------------------------- need the .NET 8 (or newer) SDK
where dotnet >nul 2>nul
if errorlevel 1 goto :nodotnet
dotnet --list-sdks | findstr /r /c:"^[89]\." /c:"^1[0-9]\." >nul
if errorlevel 1 goto :nodotnet
echo   Using .NET SDK:
dotnet --version
echo.

echo   Building (first time downloads Avalonia and the .NET runtime, about 100 MB)...
if exist publish rmdir /s /q publish >nul 2>nul
dotnet publish SpotifyLauncher.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true ^
  -p:DebugType=None -p:DebugSymbols=false -o publish
if errorlevel 1 goto :fail
if not exist "publish\SpotifyLauncher.exe" goto :fail

copy /y "publish\SpotifyLauncher.exe" "SpotifyLauncher.exe" >nul
if errorlevel 1 (
  echo.
  echo   Built publish\SpotifyLauncher.exe, but couldn't copy it here.
  echo   Close any running Spotify Launcher and copy it by hand.
) else (
  rmdir /s /q publish >nul 2>nul
  rmdir /s /q obj >nul 2>nul
  rmdir /s /q bin >nul 2>nul
  echo.
  echo   Done!  SpotifyLauncher.exe is in this folder.
  echo   Pin it to your taskbar or make a shortcut.
)
echo.
pause
exit /b 0

:nodotnet
echo   The .NET 8 SDK wasn't found.
echo.
where winget >nul 2>nul
if errorlevel 1 goto :getdotnet
choice /m "  Install the .NET 8 SDK now with winget"
if errorlevel 2 goto :getdotnet
winget install -e --id Microsoft.DotNet.SDK.8 --accept-source-agreements --accept-package-agreements
echo.
echo   The SDK is installed. Close this window and run build_exe.bat again.
pause
exit /b 0

:getdotnet
echo   Get it from https://dotnet.microsoft.com/download (the "SDK" button),
echo   then run build_exe.bat again.
pause
exit /b 1

:fail
echo.
echo   Something went wrong while building. Scroll up to see the first error.
echo   If you can, copy the first few "error" lines and send them to me.
echo.
pause
exit /b 1

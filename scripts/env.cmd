@echo off
rem Shared helper (called by install.bat / build.bat / run.bat).
rem Sets DOTNET to a dotnet with the .NET 10 SDK (the app targets net10.0):
rem first the local install, then the system one.

set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
for %%I in ("%~dp0..") do set "ROOT_DIR=%%~fI"
if not defined DOTNET_INSTALL_DIR set "DOTNET_INSTALL_DIR=%LOCALAPPDATA%\Microsoft\dotnet"
set "DOTNET="

if not exist "%DOTNET_INSTALL_DIR%\dotnet.exe" goto :try_system
"%DOTNET_INSTALL_DIR%\dotnet.exe" --list-sdks 2>nul | findstr /b /c:"10." >nul || goto :try_system
set "DOTNET=%DOTNET_INSTALL_DIR%\dotnet.exe"
set "DOTNET_ROOT=%DOTNET_INSTALL_DIR%"
set "PATH=%DOTNET_INSTALL_DIR%;%PATH%"
goto :eof

:try_system
where dotnet >nul 2>&1 || goto :eof
dotnet --list-sdks 2>nul | findstr /b /c:"10." >nul || goto :eof
set "DOTNET=dotnet"
goto :eof

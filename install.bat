@echo off
rem Instala (se necessario) o .NET SDK 10 em %LOCALAPPDATA%\Microsoft\dotnet e restaura os pacotes NuGet.
rem Uso: install.bat
setlocal
call "%~dp0scripts\env.cmd"
cd /d "%ROOT_DIR%"

if defined DOTNET (
  echo [tugaedit] .NET SDK encontrado: %DOTNET%
  goto :restore
)

echo [tugaedit] A instalar o .NET SDK 10 em %DOTNET_INSTALL_DIR% ...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference='Stop';" ^
  "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12;" ^
  "$s = Join-Path $env:TEMP 'dotnet-install.ps1';" ^
  "Invoke-WebRequest -UseBasicParsing 'https://dot.net/v1/dotnet-install.ps1' -OutFile $s;" ^
  "& $s -Channel 10.0 -InstallDir $env:DOTNET_INSTALL_DIR;" ^
  "Remove-Item $s"
if errorlevel 1 (
  echo ERRO: a instalacao do .NET falhou.
  exit /b 1
)

call "%~dp0scripts\env.cmd"
if not defined DOTNET (
  echo ERRO: .NET SDK 10 continua sem ser encontrado apos a instalacao.
  exit /b 1
)

:restore
echo [tugaedit] A restaurar pacotes NuGet ...
"%DOTNET%" restore TugaEdit.sln || exit /b 1

echo.
echo Pronto. Proximos passos: build.bat  e  run.bat
endlocal

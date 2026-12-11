@echo off
rem Arranca a aplicacao.
rem Uso: run.bat [Debug^|Release] [-- argumentos para a app]
setlocal
call "%~dp0scripts\env.cmd"
if not defined DOTNET (
  echo ERRO: .NET SDK 10 nao encontrado. Corre primeiro install.bat
  exit /b 1
)
cd /d "%ROOT_DIR%"

set "CONFIG=Debug"
if /i "%~1"=="debug"   ( set "CONFIG=Debug"   & shift )
if /i "%~1"=="release" ( set "CONFIG=Release" & shift )
if "%~1"=="--" shift

set "APP_ARGS="
:collect
if "%~1"=="" goto :run
set APP_ARGS=%APP_ARGS% %1
shift
goto :collect

:run
"%DOTNET%" run --project src\TugaEdit.App -c %CONFIG% -- %APP_ARGS%
endlocal

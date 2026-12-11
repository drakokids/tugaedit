@echo off
rem Compila a solucao e corre os testes.
rem Uso: build.bat [Debug^|Release] [--no-test]
setlocal
call "%~dp0scripts\env.cmd"
if not defined DOTNET (
  echo ERRO: .NET SDK 10 nao encontrado. Corre primeiro install.bat
  exit /b 1
)
cd /d "%ROOT_DIR%"

set "CONFIG=Debug"
set "RUN_TESTS=1"

:args
if "%~1"=="" goto :build
if /i "%~1"=="debug"     ( set "CONFIG=Debug"   & shift & goto :args )
if /i "%~1"=="release"   ( set "CONFIG=Release" & shift & goto :args )
if /i "%~1"=="--no-test" ( set "RUN_TESTS=0"    & shift & goto :args )
echo Argumento desconhecido: %~1  (uso: build.bat [Debug^|Release] [--no-test])
exit /b 2

:build
echo [tugaedit] Build (%CONFIG%)
"%DOTNET%" build TugaEdit.sln -c %CONFIG% || exit /b 1

if "%RUN_TESTS%"=="1" (
  echo [tugaedit] Testes
  "%DOTNET%" test TugaEdit.sln -c %CONFIG% --no-build || exit /b 1
)
endlocal

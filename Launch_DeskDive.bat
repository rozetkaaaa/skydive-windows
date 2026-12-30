@echo off
chcp 65001 >nul
setlocal
set "APP_DIR=%~dp0"
set "SKYDIVE_EXE=%APP_DIR%DeskDiveTray.exe"

echo [Skydive v17.0.0] Launching DeskDiveTray...

if not exist "%SKYDIVE_EXE%" (
    echo [FAIL] Не найден исполняемый файл Skydive v17.0.0: "%SKYDIVE_EXE%"
    echo Запустите Build_Skydive.bat для сборки.
    pause
    exit /b 1
)

set "HAS_ARGS=0"
if not "%~1"=="" set "HAS_ARGS=1"
set "FORCE_DETACH_ARG=--force-detach"

:check_args
if "%~1"=="" goto do_launch
if /i "%~1"=="--detached" set "FORCE_DETACH_ARG="
if /i "%~1"=="--no-detach" set "FORCE_DETACH_ARG="
shift
goto check_args

:do_launch
if "%HAS_ARGS%"=="0" (
    start "" /D "%APP_DIR%" "%SKYDIVE_EXE%" --force-detach
) else if defined FORCE_DETACH_ARG (
    start "" /D "%APP_DIR%" "%SKYDIVE_EXE%" %* %FORCE_DETACH_ARG%
) else (
    start "" /D "%APP_DIR%" "%SKYDIVE_EXE%" %*
)
exit /b 0

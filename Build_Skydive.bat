@echo off
chcp 65001 >nul
setlocal

set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"

set "FW=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
set "WINMD=%SystemRoot%\System32\WinMetadata"
set "CSC=%FW%\csc.exe"
set "SRC_DIR=%ROOT%\Skydive"
set "MANIFEST=%SRC_DIR%\Skydive.manifest"
set "OUT_EXE=%ROOT%\DeskDiveTray.exe"
set "OUT_NEW=%ROOT%\DeskDiveTray.exe.new"
set "OUT_CONFIG=%ROOT%\DeskDiveTray.exe.config"
set "OUT_PDB=%ROOT%\DeskDiveTray.pdb"
set "OUT_PDB_NEW=%ROOT%\DeskDiveTray.new.pdb"

if not exist "%CSC%" (
    echo [FAIL] Compiler not found: %CSC%
    echo COMPILE_RC=1
    exit /b 1
)

if not exist "%SRC_DIR%\*.cs" (
    echo [FAIL] No C# sources found in %SRC_DIR%
    echo COMPILE_RC=1
    exit /b 1
)

if not exist "%MANIFEST%" (
    echo [FAIL] Manifest not found: %MANIFEST%
    echo COMPILE_RC=1
    exit /b 1
)

if exist "%OUT_NEW%" del /f /q "%OUT_NEW%" >nul 2>&1
if exist "%OUT_PDB_NEW%" del /f /q "%OUT_PDB_NEW%" >nul 2>&1
if exist "%ROOT%\DeskDiveTray.pdb.pdb" del /f /q "%ROOT%\DeskDiveTray.pdb.pdb" >nul 2>&1

echo [BUILD] Compiling Skydive v17.0.0 (x64, C# 5.0, /warn:4 /warnaserror+) to %OUT_NEW% ...
"%CSC%" /nologo /platform:x64 /target:winexe /optimize+ /debug:pdbonly /utf8output /warn:4 /warnaserror+ ^
    /win32manifest:"%MANIFEST%" ^
    /out:"%OUT_NEW%" ^
    /pdb:"%OUT_PDB_NEW%" ^
    /r:"%FW%\WPF\PresentationFramework.dll" ^
    /r:"%FW%\WPF\PresentationCore.dll" ^
    /r:"%FW%\WPF\WindowsBase.dll" ^
    /r:"%FW%\WPF\UIAutomationClient.dll" ^
    /r:"%FW%\WPF\UIAutomationTypes.dll" ^
    /r:"%FW%\System.Xaml.dll" ^
    /r:"%FW%\System.Windows.Forms.dll" ^
    /r:"%FW%\System.Drawing.dll" ^
    /r:"%FW%\System.Web.Extensions.dll" ^
    /r:"%FW%\System.Security.dll" ^
    /r:"%FW%\System.Runtime.dll" ^
    /r:"%FW%\System.Runtime.WindowsRuntime.dll" ^
    /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
    /r:"%WINMD%\Windows.Foundation.winmd" ^
    /r:"%WINMD%\Windows.Globalization.winmd" ^
    /r:"%WINMD%\Windows.Graphics.winmd" ^
    /r:"%WINMD%\Windows.Media.winmd" ^
    /r:"%WINMD%\Windows.Storage.winmd" ^
    "%SRC_DIR%\*.cs"

set "RC=%errorlevel%"
if not "%RC%"=="0" (
    if exist "%OUT_NEW%" del /f /q "%OUT_NEW%" >nul 2>&1
    if exist "%OUT_PDB_NEW%" del /f /q "%OUT_PDB_NEW%" >nul 2>&1
    echo COMPILE_RC=%RC%
    echo [FAIL] Build failed with code %RC%
    exit /b %RC%
)

move /y "%OUT_NEW%" "%OUT_EXE%" >nul 2>&1
if errorlevel 1 (
    echo [FAIL] Compilation succeeded, but could not replace "%OUT_EXE%" because DeskDiveTray.exe is running or locked.
    echo [INFO] Stop DeskDiveTray.exe and re-run Build_Skydive.bat, or inspect "%OUT_NEW%".
    echo COMPILE_RC=2
    exit /b 2
)

if exist "%OUT_PDB_NEW%" (
    move /y "%OUT_PDB_NEW%" "%OUT_PDB%" >nul 2>&1
)

(
    echo ^<?xml version="1.0" encoding="utf-8"?^>
    echo ^<configuration^>
    echo   ^<startup^>
    echo     ^<supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8"/^>
    echo   ^</startup^>
    echo   ^<runtime^>
    echo     ^<AppContextSwitchOverrides value="Switch.System.Windows.DoNotScaleForDpiChanges=false;Switch.System.Windows.DoNotUsePresentationDpiCapabilityTier2OrGreater=false"/^>
    echo   ^</runtime^>
    echo ^</configuration^>
) > "%OUT_CONFIG%"

echo COMPILE_RC=0
echo [OK] Build succeeded: %OUT_EXE%
exit /b 0

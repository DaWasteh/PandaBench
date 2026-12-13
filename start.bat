@echo off
setlocal EnableExtensions

pushd "%~dp0" >nul || exit /b 1

set "APP_EXE=%~dp0src\PandaBench.App\bin\Release\net10.0-windows\PandaBench.App.exe"
if not exist "%APP_EXE%" (
    echo Baue PandaBench Release-Build...
    call "%~dp0setup.bat"
    if errorlevel 1 (
        popd >nul
        exit /b 1
    )
)

set "LAUNCHER=%~dp0start.vbs"
if not exist "%LAUNCHER%" (
    echo [Fehler] start.vbs wurde nicht gefunden.
    popd >nul
    exit /b 1
)

wscript.exe //nologo "%LAUNCHER%"
set "RC=%ERRORLEVEL%"
popd >nul
exit /b %RC%

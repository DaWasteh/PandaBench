@echo off
setlocal EnableExtensions

pushd "%~dp0" >nul || exit /b 1

set "PROJECT=src\PandaBench.App\PandaBench.App.csproj"
set "OUTPUT=artifacts\standalone\PandaBench-win-x64"
set "ROOT_EXE=%~dp0PandaBench.exe"

echo PandaBench - Standalone Publish
echo ==============================
echo.

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [Fehler] dotnet wurde nicht gefunden. Bitte .NET 10 SDK installieren und PATH pruefen.
    popd >nul
    exit /b 1
)

if not exist "%PROJECT%" (
    echo [Fehler] %PROJECT% wurde nicht gefunden. publish.bat muss aus dem Repository-Root gestartet werden.
    popd >nul
    exit /b 1
)

echo [1/3] Publish (Release, win-x64, self-contained, single-file)...
if exist "%OUTPUT%" rmdir /s /q "%OUTPUT%"
if errorlevel 1 goto :fail
dotnet publish "%PROJECT%" ^
    --configuration Release ^
    --runtime win-x64 ^
    --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:DebugType=none ^
    -p:DebugSymbols=false ^
    --output "%OUTPUT%"
if errorlevel 1 goto :fail

if not exist "%OUTPUT%\PandaBench.App.exe" (
    echo.
    echo [Fehler] Publish war erfolgreich, aber die EXE wurde nicht gefunden:
    echo         %OUTPUT%\PandaBench.App.exe
    popd >nul
    exit /b 1
)

echo [2/3] Erstelle PandaBench.exe im Standalone-Ordner und Repository-Root...
if exist "%OUTPUT%\PandaBench.exe" del /f /q "%OUTPUT%\PandaBench.exe" >nul 2>nul
mklink /H "%OUTPUT%\PandaBench.exe" "%OUTPUT%\PandaBench.App.exe" >nul 2>nul
if errorlevel 1 (
    copy /Y "%OUTPUT%\PandaBench.App.exe" "%OUTPUT%\PandaBench.exe" >nul
    if errorlevel 1 goto :fail
)

if exist "%ROOT_EXE%" del /f /q "%ROOT_EXE%" >nul 2>nul
mklink /H "%ROOT_EXE%" "%OUTPUT%\PandaBench.App.exe" >nul 2>nul
if errorlevel 1 (
    copy /Y "%OUTPUT%\PandaBench.App.exe" "%ROOT_EXE%" >nul
    if errorlevel 1 goto :fail
)

(
    echo PandaBench - Schnellstart ^(Windows^)
    echo =========================================================================
    echo.
    echo 1. PandaBench.exe ^(oder PandaBench.App.exe^) doppelklicken. Keine .NET-Installation noetig.
    echo 2. Die Suite pandabench-v1 ist zusaetzlich eingebettet: selbst wenn nur PandaBench.exe
    echo    allein kopiert wird, stehen alle Benchmark-Assets automatisch bereit.
    echo 3. Alle Ergebnisse, Runs, One-Shot-Artefakte und Einstellungen werden ueber alle
    echo    Startarten ^(PandaBench.exe, start.bat, start.vbs, CLI^) unter
    echo      %%LOCALAPPDATA%%\PandaBench  ^(konfigurierbar via PANDABENCH_DATA_ROOT^)
    echo    geteilt. In einem Git-Checkout werden abgeschlossene Laeufe zusaetzlich automatisch
    echo    in archive\ ^(archive\pandabench-v1\ + archive\runs\^) gespiegelt, damit neue
    echo    Ergebnisse direkt in VS Code / git status committet und gepusht werden koennen.
) > "%OUTPUT%\LIESMICH.txt"

echo.
echo [3/3] Fertig. Lokale Release-EXE liegt bereit:
echo   %ROOT_EXE%
echo   %OUTPUT%\PandaBench.exe
echo   %OUTPUT%\PandaBench.App.exe
echo.
echo Runs, Archiv und Einstellungen werden gemeinsam unter %%LOCALAPPDATA%%\PandaBench geteilt;
echo abgeschlossene Laeufe werden im Git-Checkout automatisch nach archive\ gespiegelt.

popd >nul
exit /b 0

:fail
echo.
echo [Fehler] Publish ist fehlgeschlagen.
popd >nul
exit /b 1

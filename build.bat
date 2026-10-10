@echo off
setlocal
REM ============================================================
REM  GCSAR GeoTrace - build GCSAR.GeoTrace.exe and a desktop shortcut
REM  Usage:  build.bat          -> small exe, needs .NET 8 Desktop Runtime (already on this PC with the SDK)
REM          build.bat full     -> self-contained exe for other PCs (no .NET needed there; ~70 MB;
REM                                needs internet once to download the runtime packs)
REM ============================================================
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 goto nosdk
dotnet --list-sdks | findstr /r "^[89]\. ^1[0-9]\." >nul
if errorlevel 1 goto nosdk

set SC=false
set OUT=publish
if /i "%~1"=="full" (
  set SC=true
  set OUT=publish-full
)

echo.
echo Building GCSAR GeoTrace  (self-contained=%SC%) ...
dotnet publish "src\GCSAR.GeoTrace.App\GCSAR.GeoTrace.App.csproj" -c Release -r win-x64 --self-contained %SC% ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o "%OUT%"
if errorlevel 1 goto failed

set EXE=%~dp0%OUT%\GCSAR.GeoTrace.exe
echo Creating desktop shortcut ...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$d=[Environment]::GetFolderPath('Desktop'); $s=(New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $d 'GCSAR GeoTrace.lnk')); $s.TargetPath='%EXE%'; $s.WorkingDirectory='%~dp0%OUT%'; $s.Description='Google Earth image to AutoCAD at true scale'; $s.Save()"

echo.
echo Done:  %EXE%
echo A shortcut "GCSAR GeoTrace" was added to your desktop.
explorer "%~dp0%OUT%"
goto end

:nosdk
echo.
echo .NET 8 SDK (or newer) was not found.
echo Install it from: https://dotnet.microsoft.com/download/dotnet/8.0
echo then run build.bat again.
goto end

:failed
echo.
echo BUILD FAILED - copy the messages above and send them.

:end
echo.
pause

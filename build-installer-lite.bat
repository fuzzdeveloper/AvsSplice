@echo off
setlocal EnableExtensions

rem Lite variant of build-installer-full.bat: framework-dependent publish with no
rem installer-extras (no FFmpeg, LSMASH, AviSynth+ or VC++ redistributables).
rem The only shipped third-party files are the app's NuGet dependencies (NAudio
rem and the MCP SDK assemblies) and the .NET assemblies the runtime provides, so
rem the target machine needs the .NET 10 Desktop Runtime installed.

if "%~1"=="" goto :usage
set "VERSION=%~1"

rem Accept 1, 0.1, 1.2.3 or 1.2.3.4 (numeric dotted components only).
powershell -NoProfile -ExecutionPolicy Bypass -Command "if ($env:VERSION -notmatch '^[0-9]+(\.[0-9]+){0,3}$') { exit 1 }"
if errorlevel 1 (
    echo Invalid version "%VERSION%". Use 1, 0.1, 1.2.3 or 1.2.3.4.
    exit /b 1
)

rem Windows file-version resources need four numeric components.
for /f "usebackq delims=" %%V in (`powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = $env:VERSION.Split('.'); while ($p.Count -lt 4) { $p += '0' }; $p -join '.'"`) do set "VERSION4=%%V"
if not defined VERSION4 (
    echo Could not prepare the four-part installer version.
    exit /b 1
)

set "ROOT=%~dp0"
set "PUBLISH=%ROOT%artifacts\publish-lite"
set "OUTPUT=%ROOT%artifacts\installer"

taskkill /f /im AvsSplice.App.exe >nul 2>&1

echo Publishing AvsSplice %VERSION% (lite, framework-dependent)...
if exist "%PUBLISH%" rmdir /s /q "%PUBLISH%"
if not exist "%PUBLISH%" mkdir "%PUBLISH%"
dotnet publish "%ROOT%src\AvsSplice.App\AvsSplice.App.csproj" -c Release -r win-x64 --self-contained false ^
    -p:SatelliteResourceLanguages=en ^
    -p:Version=%VERSION% -p:DebugType=None -p:DebugSymbols=false -o "%PUBLISH%" --nologo
if errorlevel 1 goto :fail

rem License and third-party notices must travel with the binaries. The shared
rem notices file splits its sections by installer variant, so only its "all
rem installer versions" section applies here (NAudio and the MCP SDK are the
rem only bundled dependencies).
echo Adding license files...
copy /y "%ROOT%LICENSE.txt" "%PUBLISH%\LICENSE.txt" >nul
if errorlevel 1 goto :fail
set "NOTICES_FILE=%ROOT%installer\THIRD-PARTY-NOTICES.txt"
if not exist "%NOTICES_FILE%" (
    echo ERROR: %NOTICES_FILE% is missing; the release would ship without notices.
    goto :fail
)
copy /y "%NOTICES_FILE%" "%PUBLISH%\THIRD-PARTY-NOTICES.txt" >nul
if errorlevel 1 goto :fail

rem Fail early if the publish still picked up bundled extras from another build.
for %%F in (ffmpeg.exe ffprobe.exe AviSynth.dll) do if exist "%PUBLISH%\%%F" (
    echo ERROR: %PUBLISH%\%%F must not be part of the lite installer.
    goto :fail
)

set "ISCC="
for %%P in (
    "%ProgramFiles%\Inno Setup 7\ISCC.exe"
    "%ProgramFiles(x86)%\Inno Setup 7\ISCC.exe"
    "%LocalAppData%\Programs\Inno Setup 7\ISCC.exe"
    "%ProgramFiles%\Inno Setup 7 (x64)\ISCC.exe"
    "%ProgramFiles%\Inno Setup 6\ISCC.exe"
    "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
    "%LocalAppData%\Programs\Inno Setup 6\ISCC.exe"
) do if exist "%%~P" set "ISCC=%%~P"
if not defined ISCC for /f "delims=" %%I in ('where iscc 2^>nul') do set "ISCC=%%I"
if not defined ISCC (
    echo Inno Setup compiler ^(ISCC.exe^) was not found.
    echo Install Inno Setup 7 from https://jrsoftware.org/isdl.php, or add ISCC to PATH.
    goto :fail
)

if not exist "%OUTPUT%" mkdir "%OUTPUT%"
echo Building installer...
"%ISCC%" /Qp /DMyAppLite=1 /DMyAppVersion=%VERSION% /DMyAppVersion4=%VERSION4% "%ROOT%installer\AvsSplice.iss"
if errorlevel 1 goto :fail

echo.
echo Built: %OUTPUT%\AvsSplice-lite-%VERSION%-setup.exe
exit /b 0

:usage
echo Usage: build-installer-lite.bat ^<version^>
echo Example: build-installer-lite.bat 0.1
exit /b 1

:fail
echo.
echo Installer build failed.
exit /b 1

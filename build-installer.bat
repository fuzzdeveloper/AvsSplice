@echo off
setlocal EnableExtensions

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
set "PUBLISH=%ROOT%artifacts\publish"
set "OUTPUT=%ROOT%artifacts\installer"
set "EXTRAS=%ROOT%installer-extras"

taskkill /f /im AvsSplice.App.exe >nul 2>&1

echo Publishing AvsSplice %VERSION%...
if exist "%PUBLISH%" rmdir /s /q "%PUBLISH%"
if not exist "%PUBLISH%" mkdir "%PUBLISH%"
dotnet publish "%ROOT%src\AvsSplice.App\AvsSplice.App.csproj" -c Release -r win-x64 --self-contained true ^
    -p:Version=%VERSION% -p:DebugType=None -p:DebugSymbols=false -o "%PUBLISH%" --nologo
if errorlevel 1 goto :fail

set "HAS_EXTRAS="
for /f "delims=" %%F in ('dir /b /a "%EXTRAS%" 2^>nul') do set "HAS_EXTRAS=1"
if defined HAS_EXTRAS (
    echo Adding installer-extras...
    robocopy "%EXTRAS%" "%PUBLISH%" /E /NFL /NDL /NJH /NJS /NP >nul
    if errorlevel 8 goto :fail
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
"%ISCC%" /Qp /DMyAppVersion=%VERSION% /DMyAppVersion4=%VERSION4% "%ROOT%installer\AvsSplice.iss"
if errorlevel 1 goto :fail

echo.
echo Built: %OUTPUT%\AvsSplice-%VERSION%-setup.exe
exit /b 0

:usage
echo Usage: build-installer.bat ^<version^>
echo Example: build-installer.bat 0.1
exit /b 1

:fail
echo.
echo Installer build failed.
exit /b 1

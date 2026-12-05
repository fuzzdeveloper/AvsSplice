@echo off
setlocal EnableExtensions

rem Repairs C# IntelliSense squiggles ("CS7069: ... claims it is defined in
rem 'WindowsBase', but it could not be found") that appear for every type even
rem though the project builds fine. The C# Dev Kit / Roslyn language service
rem caches design-time project data here; dropping it forces a clean rebuild.

echo.
echo Clearing the C# Dev Kit language-service cache...

set "CACHE=%LOCALAPPDATA%\Microsoft\dotnet-projectdata"

if exist "%CACHE%" (
    rmdir /s /q "%CACHE%"
    if exist "%CACHE%" (
        echo FAILED to delete: %CACHE%
        echo Close VS Code first, then run this again.
        goto :done
    )
    echo Deleted: %CACHE%
) else (
    echo Already clear: %CACHE%
)

:done
echo.
echo Next: in VS Code press  Ctrl+Shift+P  and run  "Developer: Reload Window".
echo.
pause

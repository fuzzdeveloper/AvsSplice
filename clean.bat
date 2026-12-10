@echo off
taskkill /f /im AvsSplice.App.exe
timeout /t 1 /nobreak
pushd "%~dp0\src"
for /D %%D in (*) do (
    rmdir /s /q %%D\obj
    rmdir /s /q %%D\bin
)
popd
pushd "%~dp0\tests"
for /D %%D in (*) do (
    rmdir /s /q %%D\obj
    rmdir /s /q %%D\bin
)
popd
pushd "%~dp0\artifacts"
for /D %%D in (publish*) do (
    rmdir /s /q %%D
)
popd

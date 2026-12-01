@echo off
taskkill /f /im AvsSplice.App.exe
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

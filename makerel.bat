@taskkill /f /im AvsSplice.App.exe
dotnet publish "%ROOT%src\AvsSplice.App\AvsSplice.App.csproj" -c Release -r win-x64 --self-contained true ^
    -p:SatelliteResourceLanguages=en -p:RuntimeFrameworkVersion=%DOTNET_RUNTIME_VERSION% -p:TargetLatestRuntimePatch=false ^
    -p:DebugType=None -p:DebugSymbols=false --nologo

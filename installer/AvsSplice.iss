; AvsSplice per-user installer (Inno Setup 7, or 6.5+).
; Build with: build-installer-full.bat <version>  (e.g. 0.1, self-contained)
; or:         build-installer-lite.bat <version>  (framework-dependent)

#ifndef MyAppVersion
  #define MyAppVersion "0.0"
#endif
#ifndef MyAppVersion4
  #define MyAppVersion4 "0.0.0.0"
#endif

; The lite flavour (build-installer-lite.bat) is framework-dependent and ships no
; bundled runtime, FFmpeg, LSMASH or VC++ redistributables. It publishes to its own
; directory and uses its own output name so full builds are left untouched.
;
; The full flavour lays installer-extras out flat in {app}: ffmpeg only finds
; avisynth.dll in its own folder (or on PATH), so tools must not sit in a subfolder.
#ifdef MyAppLite
  #define MyAppOutputBase "AvsSplice-lite-" + MyAppVersion + "-setup"
  #define MyPublishDir "..\\artifacts\\publish-lite"
#else
  #define MyAppOutputBase "AvsSplice-full-" + MyAppVersion + "-setup"
  #define MyPublishDir "..\\artifacts\\publish"
#endif

#define MyAppName "AvsSplice"
#define MyAppExeName "AvsSplice.App.exe"
#define MyAppPublisher "AvsSplice"
#define MyAppProgId "AvsSplice.Project"
#define MyAppId "{{D13CC9B7-FE9B-491B-B93A-EF6CF72D030E}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Setup
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion4}
VersionInfoVersion={#MyAppVersion4}
DefaultDirName={localappdata}\Programs\AvsSplice
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesAssociations=yes
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes
UsePreviousGroup=yes
OutputDir=..\artifacts\installer
OutputBaseFilename={#MyAppOutputBase}
SetupIconFile=..\src\AvsSplice.App\Assets\Icons\AvsSplice.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes

; Show the licence page when the repository file is present. The installed
; LICENSE.txt (copied into the publish directory by the build scripts) is the
; copy that actually accompanies the release.
#if FileExists("..\LICENSE.txt")
LicenseFile=..\LICENSE.txt
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

; Earlier full builds put the third-party tools in a {app}\tools subfolder. They now live
; flat beside the app, so remove the whole stale folder on upgrade.
[InstallDelete]
Type: filesandordirs; Name: "{app}\tools"

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\src\AvsSplice.App\Assets\Icons\AvsSpliceProject.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Registry]
; Register the ProgID as an available handler. Do not force the .avsproj default:
; Windows 10/11 UserChoice cannot be set reliably by an installer, and clobbering
; an existing user choice would be rude.
Root: HKCU; Subkey: "Software\Classes\AvsSplice.Project"; ValueType: string; ValueName: ""; ValueData: "AvsSplice project"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\AvsSplice.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\AvsSpliceProject.ico"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\AvsSplice.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\.avsproj\OpenWithProgids"; ValueType: string; ValueName: "{#MyAppProgId}"; ValueData: ""; Flags: uninsdeletevalue

; Makes AvsSplice appear in Settings > Apps > Default apps (and its "Set default"
; UI), where the user can choose it explicitly.
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: "Software\AvsSplice\Capabilities"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\AvsSplice\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\AvsSplice\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Video Editor"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\AvsSplice\Capabilities\FileAssociations"; ValueType: string; ValueName: ".avsproj"; ValueData: "{#MyAppProgId}"; Flags: uninsdeletekey

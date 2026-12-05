#define AppName "NegaheNO Web Browser"
#ifndef AppVersion
#define AppVersion "0.0.0"
#endif
#define AppExeName "NegaheNO.WebBrowser.exe"

[Setup]
AppId={{1504DAE4-1EFB-4260-8D4D-DD555943B0E0}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=NegaheNO
DefaultDirName={localappdata}\Programs\NegaheNO Web Browser
DefaultGroupName=NegaheNO Web Browser
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\..\Assets\negahe-no.ico
UninstallDisplayIcon={app}\{#AppExeName}
OutputDir=..\..\dist
OutputBaseFilename=NegaheNO-WebBrowser-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
Uninstallable=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "..\..\dist\publish\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml,browser-data.json,profiles.json,password-vault.json,open-tabs.json,browser-errors.log,*.tmp"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\dist\MicrosoftEdgeWebView2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "installed-profile-root.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\NegaheNO Web Browser"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\NegaheNO Web Browser"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{tmp}\MicrosoftEdgeWebView2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing Microsoft Edge WebView2 Runtime..."; Flags: waituntilterminated runhidden; Check: not IsWebView2RuntimeInstalled
Filename: "{app}\{#AppExeName}"; Description: "Launch NegaheNO Web Browser"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
function IsWebView2RuntimeInstalled: Boolean;
var
  Version: string;
begin
  Result :=
    RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and (Version <> '');
  if not Result then
    Result :=
      RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and (Version <> '');
  if not Result then
    Result :=
      RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) and (Version <> '');
end;

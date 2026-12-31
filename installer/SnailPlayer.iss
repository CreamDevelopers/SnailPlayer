; SnailPlayer installer (Inno Setup 7.1). Built by build/installer.ps1, which publishes the app to SourceDir first.
#ifndef AppVersion
  #error Build with build/installer.ps1, which passes the version from Directory.Build.props
#endif
#define App "SnailPlayer"
#define Exe "SnailPlayer.exe"
#define Prog "SnailPlayer.Media"

[Setup]
AppId={{B7C41D0E-5A92-4E36-8F17-D3A06C9E2B54}
AppName={#App}
AppVersion={#AppVersion}
AppPublisher=snailbyte
DefaultDirName={autopf}\{#App}
DisableProgramGroupPage=yes
; Per-user by default (no UAC); "all users" can be chosen in the dialog or with /ALLUSERS.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
MinVersion=10.0.19041
WizardStyle=modern dynamic hidebevels
WizardImageFile=
WizardSmallImageFile={#Logo}
ShowLanguageDialog=auto
SetupIconFile=..\src\SnailPlayer.App\Assets\Snail.ico
UninstallDisplayIcon={app}\{#Exe}
OutputDir=..\out\installer
OutputBaseFilename=SnailPlayer-Setup-{#AppVersion}-x64
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=force
RestartApplications=no
ChangesAssociations=yes

[Languages]
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ja.OpenWith=音楽・動画ファイルの「プログラムから開く」に追加する
en.OpenWith=Add to "Open with" for music and video files
ja.RemoveData=ライブラリ・プレイリスト・設定も削除しますか？%n「いいえ」を選ぶと残り、再インストールしたときにそのまま使えます。
en.RemoveData=Also remove the library, playlists and settings?%nChoose No to keep them for a later installation.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked
Name: "openwith"; Description: "{cm:OpenWith}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#App}"; Filename: "{app}\{#Exe}"
Name: "{autodesktop}\{#App}"; Filename: "{app}\{#Exe}"; Tasks: desktopicon

[Registry]
; "Open with" and Default Apps. The user's current default is never taken over.
Root: HKA; Subkey: "Software\Classes\{#Prog}"; ValueType: string; ValueData: "{#App}"; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\{#Prog}\DefaultIcon"; ValueType: string; ValueData: """{app}\{#Exe}"",0"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\{#Prog}\shell\open\command"; ValueType: string; ValueData: """{app}\{#Exe}"" ""%1"""; Tasks: openwith
Root: HKA; Subkey: "Software\{#App}"; Flags: uninsdeletekeyifempty; Tasks: openwith
Root: HKA; Subkey: "Software\{#App}\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#App}"; Flags: uninsdeletekey; Tasks: openwith
Root: HKA; Subkey: "Software\{#App}\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "{#App}"; Tasks: openwith
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#App}"; ValueData: "Software\{#App}\Capabilities"; Flags: uninsdeletevalue; Tasks: openwith
#define Rest "kt4 kt3 ktc mp3 flac wav aif aiff ogg oga opus m4a aac alac wma bcstm ape wv tta mpc dsf dff tak ac3 dts mka weba spx mp2 caf amr mp4 m4v mov webm mkv avi flv wmv ogv m2ts mts mpg mpeg vob 3gp "
#define Ext ""
#sub OneType
  #expr Ext = Copy(Rest, 1, Pos(" ", Rest) - 1), Rest = Copy(Rest, Pos(" ", Rest) + 1)
Root: HKA; Subkey: "Software\Classes\.{#Ext}\OpenWithProgids"; ValueType: string; ValueName: "{#Prog}"; ValueData: ""; Flags: uninsdeletevalue; Tasks: openwith
Root: HKA; Subkey: "Software\{#App}\Capabilities\FileAssociations"; ValueType: string; ValueName: ".{#Ext}"; ValueData: "{#Prog}"; Tasks: openwith
#endsub
#define I
#for {I = 0; Len(Rest) > 0; I++} OneType

[Run]
Filename: "{app}\{#Exe}"; Description: "{cm:LaunchProgram,{#App}}"; Flags: nowait postinstall skipifsilent

[Code]
// Library, settings and playlists live in %LOCALAPPDATA%\SnailPlayer. Kept unless the user asks to remove them.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if (CurUninstallStep <> usPostUninstall) or UninstallSilent then Exit;
  Data := ExpandConstant('{localappdata}\SnailPlayer');
  if not DirExists(Data) then Exit;
  if SuppressibleMsgBox(CustomMessage('RemoveData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    DelTree(Data, True, True, True);
end;

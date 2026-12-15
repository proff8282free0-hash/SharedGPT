#ifndef PayloadDir
  #error Supply /DPayloadDir with the absolute path of the extracted Windows release.
#endif

#ifndef ReleaseVersion
  #error Supply /DReleaseVersion with the three-part release version, for example 1.6.0.
#endif

; All eight SHA-256 values come from the independently verified release ZIP.
#if !Defined(ChatSha256) || !Defined(BridgeSha256)
  #error Supply ChatSha256 and BridgeSha256.
#endif
#if !Defined(ConnectRuSha256) || !Defined(DisconnectRuSha256) || !Defined(ConnectEnSha256) || !Defined(DisconnectEnSha256)
  #error Supply ConnectRuSha256, DisconnectRuSha256, ConnectEnSha256 and DisconnectEnSha256.
#endif
#if !Defined(GuideRuSha256) || !Defined(GuideEnSha256)
  #error Supply GuideRuSha256 and GuideEnSha256.
#endif

#define PayloadRoot AddBackslash(PayloadDir)
#define ChatExe "Общий чат GPT.exe"
#define BridgeExe "SharedGpt.Mcp.exe"

; Validate the exact release bytes, including the line endings of both pairs of scripts.
#if LowerCase(GetSHA256OfFile(PayloadRoot + ChatExe)) != LowerCase(ChatSha256)
  #error Unexpected desktop executable for this release.
#endif
#if LowerCase(GetSHA256OfFile(PayloadRoot + BridgeExe)) != LowerCase(BridgeSha256)
  #error Unexpected Codex bridge for this release.
#endif
#if LowerCase(GetSHA256OfFile(PayloadRoot + "Подключить Codex.cmd")) != LowerCase(ConnectRuSha256)
  #error Unexpected Подключить Codex.cmd.
#endif
#if LowerCase(GetSHA256OfFile(PayloadRoot + "Отключить Codex.cmd")) != LowerCase(DisconnectRuSha256)
  #error Unexpected Отключить Codex.cmd.
#endif
#if LowerCase(GetSHA256OfFile(PayloadRoot + "Connect Codex.cmd")) != LowerCase(ConnectEnSha256)
  #error Unexpected Connect Codex.cmd.
#endif
#if LowerCase(GetSHA256OfFile(PayloadRoot + "Disconnect Codex.cmd")) != LowerCase(DisconnectEnSha256)
  #error Unexpected Disconnect Codex.cmd.
#endif
#if LowerCase(GetSHA256OfFile(PayloadRoot + "Начать здесь.txt")) != LowerCase(GuideRuSha256)
  #error Unexpected Начать здесь.txt.
#endif
#if LowerCase(GetSHA256OfFile(PayloadRoot + "Start here.txt")) != LowerCase(GuideEnSha256)
  #error Unexpected Start here.txt.
#endif

#if GetVersionNumbersString(PayloadRoot + ChatExe) != ReleaseVersion + ".0"
  #error ReleaseVersion must match the Windows application file version.
#endif

[Setup]
AppId=SharedGPT.Windows.x64
AppName={cm:ChatName}
AppVersion={#ReleaseVersion}
AppPublisher=proff8282free0-hash
VersionInfoVersion={#ReleaseVersion}.0
VersionInfoProductName=Shared GPT Chat
VersionInfoDescription=Shared GPT Chat Setup
OutputBaseFilename=SharedGPT-Setup-{#ReleaseVersion}-x64
SetupIconFile=..\desktop\app.ico
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\SharedGPT
DefaultGroupName=SharedGPT
AllowNoIcons=yes
DisableProgramGroupPage=no
DisableDirPage=no
DisableWelcomePage=no
WizardStyle=modern
UninstallDisplayIcon={app}\{#ChatExe}
UsePreviousAppDir=yes
UsePreviousTasks=no
CloseApplications=no
RestartApplications=no
Compression=lzma2/normal
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
english.ChatName=Shared GPT Chat
russian.ChatName=Общий чат GPT
english.OpenChat=Launch Shared GPT Chat
russian.OpenChat=Запустить «Общий чат GPT»

[Messages]
english.WelcomeLabel2=This will install [name/ver] for your Windows account.%n%nClose the chat app before updating. If Codex uses a ZIP copy, keep that folder. After installation, select Connect Codex in the new app to check whether the connection can be moved.
russian.WelcomeLabel2=Мастер установит [name/ver] для вашей учётной записи Windows.%n%nПеред обновлением закройте чат. Если Codex подключён к версии из ZIP, сохраните старую папку. После установки нажмите «Подключить Codex» в новой программе, чтобы проверить возможность переноса.
english.ConfirmUninstall=Remove %1?%n%nIf Codex uses this copy, choose No and run Disconnect Codex.cmd in the installation folder first. Close Codex and the app before removal. Your saved sign-in and language settings will be kept.
russian.ConfirmUninstall=Удалить %1?%n%nЕсли к этой копии подключён Codex, выберите «Нет» и сначала запустите «Отключить Codex.cmd» в папке установки. Закройте Codex и программу. Данные входа и выбор языка сохранятся.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadRoot}{#ChatExe}"; DestDir: "{app}"; Flags: replacesameversion
Source: "{#PayloadRoot}{#BridgeExe}"; DestDir: "{app}"; Flags: replacesameversion
Source: "{#PayloadRoot}Подключить Codex.cmd"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}Отключить Codex.cmd"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}Connect Codex.cmd"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}Disconnect Codex.cmd"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}Начать здесь.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}Start here.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{cm:ChatName}"; Filename: "{app}\{#ChatExe}"; WorkingDir: "{app}"
Name: "{userdesktop}\{cm:ChatName}"; Filename: "{app}\{#ChatExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#ChatExe}"; WorkingDir: "{app}"; Description: "{cm:OpenChat}"; Flags: postinstall nowait skipifsilent unchecked

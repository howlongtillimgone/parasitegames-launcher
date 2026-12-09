; The ParasiteGames launcher's installer (Inno Setup 7). Don't compile by hand: run installer\make_installer.ps1, which
; builds the launcher, writes launcher.json with the bot's address and passes the version in. Output: dist\.
;
; - Installs for the current user with no admin prompt (Program Files for everyone, if they choose so in the dialog).
; - Start menu shortcut, a desktop one (ticked by default), an uninstaller in Windows' Installed apps.
; - The launcher updates itself by running a newer copy of this installer quietly (/VERYSILENT /UPDATE=1); it starts
;   again afterwards.
; - Uninstalling removes the launcher and its cache; games it installed stay (each has its own uninstaller).

#ifndef AppVer
  #error Run make_installer.ps1 (it passes AppVer and Stage)
#endif

[Setup]
AppId={{9B1E4C2A-5D3F-4E8B-A1C7-2F6D8E0B4A93}
AppName=ParasiteGames Launcher
AppVersion={#AppVer}
AppVerName=ParasiteGames Launcher {#AppVer}
AppPublisher=ParasiteGames
AppPublisherURL=https://discord.gg/7FPT94V4gB
AppCopyright=(c) 2026 ParasiteGames
VersionInfoVersion={#AppVer}
VersionInfoProductName=ParasiteGames Launcher
VersionInfoDescription=ParasiteGames Launcher setup
DefaultDirName={autopf}\ParasiteGames Launcher
DefaultGroupName=ParasiteGames
DisableProgramGroupPage=yes
DisableDirPage=auto
DisableReadyPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
; Windows 10 1803 or newer: they come with .NET Framework 4.7.2, which is all the launcher needs
MinVersion=10.0.17134
OutputDir=..\dist
OutputBaseFilename=ParasiteGamesLauncher_Setup_{#AppVer}
SetupIconFile=..\src\Assets\app.ico
UninstallDisplayIcon={app}\ParasiteGamesLauncher.exe
UninstallDisplayName=ParasiteGames Launcher
WizardStyle=modern dark
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
CloseApplicationsFilter=ParasiteGamesLauncher.exe
RestartApplications=no
#ifdef Sign
; Signed with Azure Artifact Signing: make_installer.ps1 defines the "artifact" sign tool (Blackthorn's SIGNING.md)
SignTool=artifact
SignedUninstaller=yes
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel1=ParasiteGames Launcher
WelcomeLabel2=This installs the ParasiteGames launcher ({#AppVer}): RNG Quest and Blackthorn in one place, and the Blackthorn PC test build for testers.%n%nNo admin rights needed.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\bin\ParasiteGamesLauncher.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\bin\Audio\*"; DestDir: "{app}\Audio"; Flags: ignoreversion
Source: "{#Stage}\launcher.json"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\ParasiteGames Launcher"; Filename: "{app}\ParasiteGamesLauncher.exe"
Name: "{autodesktop}\ParasiteGames Launcher"; Filename: "{app}\ParasiteGamesLauncher.exe"; Tasks: desktopicon

[Run]
; (also runs after a quiet self-update, so the launcher comes back by itself)
Filename: "{app}\ParasiteGamesLauncher.exe"; Description: "Open the ParasiteGames launcher"; Flags: nowait postinstall

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\ParasiteGames\Launcher\cache"
Type: filesandordirs; Name: "{localappdata}\ParasiteGames\Launcher\downloads"

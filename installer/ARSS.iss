; Stable identity: never regenerate this GUID for a later ARSS release.
; Build with scripts/build-installer.ps1, not directly with hard-coded versions.
#ifndef AppVersion
  #error AppVersion must be supplied by build-installer.ps1.
#endif
#ifndef AppFileVersion
  #error AppFileVersion must be supplied by build-installer.ps1.
#endif
#ifndef AppPlatform
  #error AppPlatform must be supplied by build-installer.ps1.
#endif
#ifndef AppSourceDir
  #error AppSourceDir must be supplied by build-installer.ps1.
#endif
#ifndef AppOutputDir
  #error AppOutputDir must be supplied by build-installer.ps1.
#endif
#ifndef AppMinimumWindowsVersion
  #error AppMinimumWindowsVersion must be supplied by build-installer.ps1.
#endif
#if VER < EncodeVer(7, 1, 0)
  #error ARSS requires Inno Setup 7.1.0 or later.
#endif

[Setup]
AppId={{69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3}
AppName=ARSS
AppVersion={#AppVersion}
AppPublisher=Pavel Vlček
VersionInfoVersion={#AppFileVersion}
VersionInfoDescription=ARSS Setup
DefaultDirName={localappdata}\Programs\ARSS
UsePreviousAppDir=yes
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion={#AppMinimumWindowsVersion}
UninstallDisplayIcon={app}\ARSS.exe
UninstallDisplayName=ARSS
SetupIconFile=..\Assets\AppIcon.ico
OutputDir={#AppOutputDir}
OutputBaseFilename=ARSS-{#AppVersion}-{#AppPlatform}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=auto
AppMutex=Local\ARSS.Installer.69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3
SetupMutex=Local\ARSS.Setup.69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3
; Never terminate the reader (including during silent updates). The app keeps
; AppMutex alive, so Setup and Uninstall ask the user to close it themselves.
CloseApplications=no
RestartApplications=no
; This is a per-user, file-only install. Keep one HKCU uninstall registry view
; for every payload architecture, so switching architecture cannot create two
; independent uninstallers for the same directory. No system DLLs are registered.
SetupArchitecture=x86
ArchitecturesInstallIn64BitMode=
#if AppPlatform == "x64"
ArchitecturesAllowed=x64compatible
#elif AppPlatform == "ARM64"
ArchitecturesAllowed=arm64
#elif AppPlatform == "x86"
ArchitecturesAllowed=x86compatible
#else
  #error Unsupported AppPlatform.
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "czech"; MessagesFile: "compiler:Languages\Czech.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Only verified, self-contained publish output is passed to the compiler.
; Do not add any InstallDelete or UninstallDelete entries for user data.
Source: "{#AppSourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\ARSS"; Filename: "{app}\ARSS.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\ARSS"; Filename: "{app}\ARSS.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\ARSS.exe"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,ARSS}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove only validated tasks owned by this installation. User data is retained.
Filename: "{app}\ARSS.exe"; Parameters: "--remove-background-tasks"; WorkingDir: "{app}"; Flags: runhidden waituntilterminated

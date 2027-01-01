; =============================================================================
; Inno Setup 6 Installer Script — Customer Issues Manager
; =============================================================================
; CRITICAL UPGRADE NOTE:
;   AppId is PERMANENT and MUST NEVER be changed across future releases so that
;   upgrading from v1.0.0 to v1.x/v2.x always installs cleanly in-place over
;   the existing installation.
;
; CRITICAL DATA SAFETY GUARANTEE (UPGRADE & UNINSTALL):
;   User application data in Standard Mode (CustomerIssues.db, Attachments/,
;   Backups/, Logs/, settings.json) is stored in the user's LocalAppData folder
;   (%LocalAppData%\CustomerIssuesManager\) — NEVER inside {app}.
;   This installer NEVER deletes or modifies user data in %LocalAppData% on
;   upgrade or uninstall. No [UninstallDelete] rule may ever target user data.
; =============================================================================

#ifndef AppVersion
  #define AppVersion "1.3.0"
#endif

#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\win-x64"
#endif

#ifndef OutputDirPath
  #define OutputDirPath "..\artifacts"
#endif

#define AppNameArabic "نظام إدارة مشاكل العملاء"
#define AppNameEnglish "Customer Issues Manager"
#define AppExeName "CustomerIssuesManager.exe"
#define AppPublisherName "Mostafa Ismail"

[Setup]
; Fixed permanent GUID — doubled opening brace escapes '{' in Inno Setup
AppId={{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}
AppName={#AppNameArabic}
AppVerName={#AppNameArabic} {#AppVersion}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#AppNameEnglish}
VersionInfoDescription={#AppNameArabic}
AppPublisher={#AppPublisherName}
DefaultDirName={autopf}\CustomerIssuesManager
DefaultGroupName={#AppNameArabic}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=no
SetupIconFile=..\CustomerIssuesManager\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppNameArabic}
OutputDir={#OutputDirPath}
OutputBaseFilename=CustomerIssuesManager-v{#AppVersion}-win-x64-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; Exclude portable.mode so installed copies ALWAYS run in Standard Mode (%LocalAppData%\CustomerIssuesManager\)
; Also defensively exclude any runtime data or debug symbols, and bundle LICENSE + NOTICE explicitly from repo root.
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "portable.mode,LICENSE,NOTICE,*.pdb,*.db,*.db-wal,*.db-shm,settings.json,Logs\*,Backups\*,Attachments\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\NOTICE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppNameArabic}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppNameArabic}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppNameArabic, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

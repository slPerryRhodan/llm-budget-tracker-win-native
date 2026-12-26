#define MyAppName "LLM Budget Tracker"
#define MyAppPublisher "LLM Budget Tracker Contributors"
#define MyAppURL "https://github.com/slPerryRhodan/llm-budget-tracker-win-native"
#define MyAppExeName "LLMBudgetTracker.exe"
#ifndef MyAppVersion
  #define MyAppVersion "0.2.8"
#endif
#ifndef MyAppArch
  #define MyAppArch "x64"
#endif
#if MyAppArch == "arm64"
  #define MyAppOutputBase "LLMBudgetTracker-Setup-" + MyAppVersion + "-arm64"
  #define MyAppArchMode "arm64"
#else
  #define MyAppOutputBase "LLMBudgetTracker-Setup-" + MyAppVersion
  #define MyAppArchMode "x64compatible"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\win-x64"
#endif

[Setup]
AppId={{7E8A5A2F-4B94-4F90-9A1D-2B4A0E5B9C11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={localappdata}\Programs\LLMBudgetTracker
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=Output
OutputBaseFilename={#MyAppOutputBase}
SetupIconFile=..\src\LLMBudgetTracker.App\Assets\AppIcon.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode={#MyAppArchMode}
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "autostart"; Description: "Launch LLM Budget Tracker at Windows login"; GroupDescription: "Startup:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "LLMBudgetTracker"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#MyAppExeName}"; Parameters: "--relaunch"; Flags: nowait; Check: WizardSilent

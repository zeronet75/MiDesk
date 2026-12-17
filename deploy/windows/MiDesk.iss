; Instalador de MiDesk para Windows (Inno Setup 6).
; Compilar desde la raíz del repo, por ejemplo:
;   ISCC.exe /DSourceDir="publish\win-x64" /DAppVersion="0.1.0" deploy\windows\MiDesk.iss
; Si no se pasan parámetros usa publish\win-x64 y la versión de debajo.

#ifndef SourceDir
  #define SourceDir "publish\win-x64"
#endif
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef CertThumb
  #define CertThumb ""
#endif

#define AppName "MiDesk"
#define AppPublisher "Juan Ramon Martin"
#define AppURL "https://github.com/zeronet75/MiDesk"
#define AppExe "MiDesk.exe"

[Setup]
AppId={{6B7C2B4E-6F1A-4C7D-9B2E-2D7C9A51C0F3}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
AppUpdatesURL={#AppURL}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
; Instalación por usuario por defecto (sin UAC); se puede pedir elevación desde el diálogo.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
OutputDir=..\..\publish\installer
OutputBaseFilename=MiDesk-{#AppVersion}-win-x64-setup
SetupIconFile=..\..\MiDesk\app.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
LicenseFile=..\..\LICENSE

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Certificado público de firma: el instalador lo añade a los almacenes del usuario.
Source: "MiDesk-CodeSigning.cer"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "certutil.exe"; Parameters: "-user -addstore Root ""{app}\MiDesk-CodeSigning.cer"""; StatusMsg: "Instalando el certificado de firma de MiDesk…"; Flags: runhidden
Filename: "certutil.exe"; Parameters: "-user -addstore TrustedPublisher ""{app}\MiDesk-CodeSigning.cer"""; Flags: runhidden
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if (CurUninstallStep = usPostUninstall) and ('{#CertThumb}' <> '') then
  begin
    Exec('certutil.exe', '-user -delstore Root {#CertThumb}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec('certutil.exe', '-user -delstore TrustedPublisher {#CertThumb}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

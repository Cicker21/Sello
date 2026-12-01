; =====================================================================
;  Instalador de Sello (Inno Setup 6)
;
;  No se compila a mano: lo genera Visual Studio > Publicar > Instalador-x64
;  (o Instalador-x86), que publica la app y llama a ISCC con estos valores:
;    /DAppVersion=2.0.0      versión (<Version> de Sello.csproj)
;    /DArch=x64 | x86        arquitectura
;    /DSourceDir=...         carpeta con la app publicada
;    /DOutputDir=...         carpeta donde dejar SelloSetup-<versión>-<arch>.exe
;
;  Siempre se instala para todos los usuarios (Program Files, pide admin una vez).
;  Los datos (%LOCALAPPDATA%\Sello\sello.db) no se tocan al instalar ni al desinstalar.
; =====================================================================

#ifndef AppVersion
  #error Falta /DAppVersion (genera el instalador con el perfil de publicación Instalador-x64)
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #error Falta /DSourceDir con la carpeta de la app publicada
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName       "Sello"
#define AppExe        "Sello.exe"
#define AppPublisher  "Cicker"
#define AppUrl        "https://github.com/Cicker21/Sello"
#define ReglaFirewall "Sello (sincronización en red local)"

[Setup]
; AppId identifica la app para actualizar y desinstalar: NO cambiarlo nunca
AppId={{09979D5F-E043-406C-BEC7-B5D865AFC3D7}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription=Instalador de {#AppName}

; Todos los usuarios: Program Files y permisos de administrador
PrivilegesRequired=admin
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#else
ArchitecturesAllowed=x86compatible
#endif
; Windows 10 1809, como Package.appxmanifest
MinVersion=10.0.17763

; Si Sello está abierto, ofrece cerrarlo antes de actualizar
CloseApplications=yes
RestartApplications=no

SetupIconFile=..\Assets\Sello.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=SelloSetup-{#AppVersion}-{#Arch}

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "escritorio"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Al actualizar, quita los archivos de la versión anterior (solo la carpeta del programa;
; los datos están en %LOCALAPPDATA%\Sello y no se tocan)
Type: filesandordirs; Name: "{app}\*"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: escritorio

[Run]
; Firewall: permite que Sello reciba conexiones de sincronización, solo en redes privadas.
; La regla es por programa (no por puerto) porque el puerto se puede cambiar en Ajustes.
; Primero se borra por si ya existía de una versión anterior.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#ReglaFirewall}"""; Flags: runhidden
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#ReglaFirewall}"" dir=in action=allow program=""{app}\{#AppExe}"" protocol=TCP profile=private enable=yes"; StatusMsg: "Configurando el firewall para la sincronización…"; Flags: runhidden
; Abrir Sello al terminar: como el usuario normal, no como administrador
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#ReglaFirewall}"""; Flags: runhidden; RunOnceId: "QuitarFirewall"

; FFmpeg Batch GUI kurulum paketi (Inno Setup 6.3 ya da yenisi).
; Elle derlemek yerine tools\build-installer.ps1 kullanın: sürümü, yayın klasörünü ve çıktı klasörünü o verir.
; Bu dosya UTF-8 (BOM'lu) kalmalıdır; BOM olmadan Türkçe harfler bozulur.
;
; Kurulum yönetici izni istemez. Program varsayılan olarak sistem sürücüsünün köküne (C:\FFmpeg Batch GUI) kurulur:
; orası yazılabilirdir ve %AppData% altında değildir; uygulama bütün verisini kendi klasöründe tutar (bkz. AppPaths).
; Kısayollar ve sağ tık menüsü yalnızca o kullanıcıya eklenir. Başlat menüsü kısayolu isteğe bağlıdır, çünkü Windows
; Başlat menüsünü %AppData% altında saklar.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef NumericVersion
  #define NumericVersion "0.0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "FFmpeg Batch GUI"
#define AppExe "FFmpegBatchGui.exe"

[Setup]
; AppId değişirse Windows bunu başka bir program sayar ve eski sürümün üzerine kurmaz; değiştirmeyin.
AppId={{8C1B3E0E-5B0A-4E0B-9C59-6C7F2B6D4A11}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=side project GAMES
VersionInfoVersion={#NumericVersion}
DefaultDirName={sd}\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=FFmpegBatchGui-{#AppVersion}-win-x64-setup
SetupIconFile=..\src\FFmpegBatchGui.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; Uygulamanın tek kopya kilidi (App.InstanceName). Program açıkken kurulum ve kaldırma kapatılmasını ister.
AppMutex=FFmpegBatchGui.SingleInstance

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
tr.Integration=Windows ile bütünleşme:
en.Integration=Windows integration:
tr.StartMenu=Başlat menüsüne kısayol ekle
en.StartMenu=Add a shortcut to the Start menu
tr.ExplorerMenu=Dosya Gezgini'nin sağ tık menüsüne “FFmpeg Batch GUI ile dönüştür” ekle
en.ExplorerMenu=Add “Convert with FFmpeg Batch GUI” to the File Explorer context menu

[Tasks]
Name: "startmenuicon"; Description: "{cm:StartMenu}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "explorermenu"; Description: "{cm:ExplorerMenu}"; GroupDescription: "{cm:Integration}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Sağ tık menüsünü uygulamanın kendisi yazar ve siler (ExplorerMenu); kayıt defteri anahtarları burada yinelenmez.
Filename: "{app}\{#AppExe}"; Parameters: "--explorer-menu on"; Tasks: explorermenu; Flags: runhidden
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// C:\ altında açılan klasör, o bilgisayardaki her kullanıcıya yazma izni devralır: başka bir hesap programın
// dosyalarını değiştirip kendi kodunu çalıştırabilirdi. Yazma izni yalnızca kuran kullanıcıya (ve yöneticilere)
// bırakılır; ötekiler programı çalıştırabilir, verileri kendi %AppData% klasörlerinde durur (bkz. AppPaths).
// Kullanıcının kendi izni verilemezse ortak izin de kaldırılmaz; yoksa program kendi klasörüne yazamazdı.
function Icacls(Arguments: String): Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\icacls.exe'), '"' + ExpandConstant('{app}') + '" ' + Arguments, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then Exit;
  // Devralınan izin silinemez: önce klasörün kendi iznine çevrilir. Üçü tek komutta verilirse silme etkisiz kalıyor.
  if Icacls('/grant "' + GetEnv('USERDOMAIN') + '\' + GetUserNameString + ':(OI)(CI)M"') then
    if Icacls('/inheritance:d') then
      Icacls('/remove:g *S-1-5-11');
end;

[UninstallDelete]
; Program kendini güncelledikçe kurulum paketinin bilmediği dosyalar kalabilir: .NET'in yeni bir WPF kitaplığı ya da
; yarım kalmış bir güncelleme. Desenler bilerek dardır; klasörü kullanıcı seçer, içinde başka programın dosyası olabilir.
Type: files; Name: "{app}\*_cor3.dll"
Type: files; Name: "{app}\*.update-old"
Type: files; Name: "{app}\*.update-new"
; Uygulama yalnızca kendi klasörüne yazar (ayarlar, kuyruk, indirilen FFmpeg). Kaldırınca geride hiçbir şey kalmaz.
Type: filesandordirs; Name: "{app}\data"
Type: filesandordirs; Name: "{app}\ffmpeg"
Type: dirifempty; Name: "{app}"

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--explorer-menu off"; Flags: runhidden; RunOnceId: "ExplorerMenuOff"

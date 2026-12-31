; paketle.ps1 ile derlenir

#define Ad "Raytopus Studio"
#define Yayinci "Yüksel Özge"
#define Exe "RaytopusStudio.exe"
; 1.0.1'e kadar
#define EskiAd "Prizma Studio"
#define EskiExe "PrizmaStudio.exe"
#define Surum GetStringFileInfo(AddBackslash(Uygulama) + Exe, PRODUCT_VERSION)

[Setup]
; hiç değişmez, yeni sürüm eskisini bununla tanır
AppId={{E01F4A26-EF26-45BF-84D3-C26FA9B7E20E}
AppName={#Ad}
AppVersion={#Surum}
AppVerName={#Ad} {#Surum}
AppPublisher={#Yayinci}
AppCopyright=© 2026 {#Yayinci}
VersionInfoVersion={#Surum}
VersionInfoCompany={#Yayinci}
VersionInfoDescription={#Ad} Setup
; yönetici olarak da çalışabiliyor, dosyaları herkesin yazabildiği yerde durmamalı
DefaultDirName={autopf}\{#Ad}
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
DisableProgramGroupPage=yes
DisableDirPage=auto
; Windows'un diline bakılmaz, İngilizce seçili gelir
LanguageDetectionMethod=none
SetupIconFile=..\RaytopusStudio\raytopus.ico
WizardStyle=modern dynamic
WizardSmallImageFile=simge.png
WizardSmallImageFileDynamicDark=simge-koyu.png
UninstallDisplayName={#Ad}
UninstallDisplayIcon={app}\{#Exe}
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes
OutputBaseFilename=RaytopusStudio-{#Surum}-setup
#ifdef Imzali
SignTool=imza
#endif

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"; LicenseFile: "terms.txt"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"; LicenseFile: "kosullar.txt"

[Messages]
BeveledLabel={#Yayinci}
en.FinishedLabel=[name] is installed on your computer. You can open it from the Start menu.
; hazır Türkçe metinlerdeki yanlışlar
tr.SelectDirBrowseLabel=İlerlemek için Sonraki üzerine tıklayın. Farklı bir klasör seçmek için Göz at üzerine tıklayın.
tr.ReadyLabel2a=Kuruluma başlamak için Kur üzerine, ayarları gözden geçirip değiştirmek için Önceki üzerine tıklayın.
tr.ReadyLabel2b=Kuruluma başlamak için Kur üzerine tıklayın.
tr.FinishedLabel=[name] bilgisayarınıza kuruldu. Başlat menüsünden açabilirsiniz.

[CustomMessages]
en.CloseFailed=%1 is running and could not be closed. Close it from its tray icon and try again.
tr.CloseFailed=Açık olan %1 kapatılamadı. Tepsideki simgesinden kapatıp yeniden deneyin.
en.RestoringCooling=Closing Raytopus and restoring the previous cooling settings...
tr.RestoringCooling=Raytopus kapatılıyor, soğutma eski hâline döndürülüyor...
en.UninstallAnyway=Uninstall Raytopus Studio anyway?
tr.UninstallAnyway=Raytopus Studio yine de kaldırılsın mı?
en.DeleteSettings=Delete your settings, profiles and device definitions too?%n%nChoose "No" if you plan to install Raytopus again.
tr.DeleteSettings=Ayarlarınız, profilleriniz ve cihaz tanımlarınız da silinsin mi?%n%nRaytopus'u yeniden kuracaksanız "Hayır" deyin.

[Tasks]
Name: "masaustu"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
Type: filesandordirs; Name: "{app}\net"; Check: DahaOnceKurulu
Type: filesandordirs; Name: "{app}\cihazlar"; Check: DahaOnceKurulu
Type: filesandordirs; Name: "{app}\lisanslar"; Check: DahaOnceKurulu
Type: files; Name: "{autoprograms}\{#EskiAd}.lnk"; Check: EskiAdlaKurulu
Type: files; Name: "{autodesktop}\{#EskiAd}.lnk"; Check: EskiAdlaKurulu
; en sonda, üsttekiler eski sürümü bu dosyadan tanıyor
Type: files; Name: "{app}\PrizmaStudio.*"; Check: EskiAdlaKurulu

[UninstallDelete]
Type: files; Name: "{app}\dil.txt"

[Files]
; sdk: Corsair'in dosyası, dağıtma izni kesinleşmedi
Source: "{#Uygulama}\*"; Excludes: "\sdk,*.pdb"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "{#Net}\*"; DestDir: "{app}\net"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#Ad}"; Filename: "{app}\{#Exe}"
Name: "{autodesktop}\{#Ad}"; Filename: "{app}\{#Exe}"; Tasks: masaustu

[Run]
Filename: "{app}\{#Exe}"; Description: "{cm:LaunchProgram,{#Ad}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
function AsilExe: String;
begin
  Result := ExpandConstant('{app}\{#Exe}');
end;

function EskiExe: String;
begin
  Result := ExpandConstant('{app}\{#EskiExe}');
end;

function EskiAdlaKurulu: Boolean;
begin
  Result := FileExists(EskiExe);
end;

function DahaOnceKurulu: Boolean;
begin
  Result := FileExists(AsilExe) or EskiAdlaKurulu;
end;

function Kapat(Dosya, Ad: String): String;
var
  Kod: Integer;
begin
  Result := '';
  if FileExists(Dosya) and Exec(Dosya, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Kod) and (Kod = 1) then
    Result := FmtMessage(CustomMessage('CloseFailed'), [Ad]);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := Kapat(EskiExe, '{#EskiAd}');
  if Result = '' then Result := Kapat(AsilExe, '{#Ad}');
end;

{ kullanıcı ayarlardan başka dil seçene kadar kurulumdaki dil geçerli }
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then SaveStringToFile(ExpandConstant('{app}\dil.txt'), ActiveLanguage, False);
end;

procedure BaslangicKaydiniSil(Deger, Dosya: String);
var
  Komut: String;
begin
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', Deger, Komut) and (Pos(Lowercase(Dosya), Lowercase(Komut)) > 0) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', Deger);
end;

{ fan ve pompa eğrileri program silinse de kalıyor }
procedure SogutmayiGeriVer;
var
  Rapor, Kalan: String;
  Satirlar: TArrayOfString;
  Kod, I: Integer;
begin
  Rapor := ExpandConstant('{tmp}\sogutma.txt');
  UninstallProgressForm.StatusLabel.Caption := CustomMessage('RestoringCooling');
  if not Exec(AsilExe, '--hand-back "' + Rapor + '"', '', SW_HIDE, ewWaitUntilTerminated, Kod) or (Kod = 0) then Exit;
  Kalan := '';
  if LoadStringsFromFile(Rapor, Satirlar) then
    for I := 0 to GetArrayLength(Satirlar) - 1 do Kalan := Kalan + Satirlar[I] + #13#10#13#10;
  if SuppressibleMsgBox(Kalan + CustomMessage('UninstallAnyway'), mbConfirmation, MB_YESNO, IDYES) <> IDYES then Abort;
end;

procedure AyarlariSor;
var
  Klasor, EskiKlasor: String;
begin
  Klasor := ExpandConstant('{%USERPROFILE}\.raytopus');
  EskiKlasor := ExpandConstant('{%USERPROFILE}\.prizma');
  if (DirExists(Klasor) or DirExists(EskiKlasor)) and (SuppressibleMsgBox(CustomMessage('DeleteSettings'),
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then begin
    DelTree(Klasor, True, True, True);
    DelTree(EskiKlasor, True, True, True);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then begin
    SogutmayiGeriVer;
    BaslangicKaydiniSil('RaytopusStudio', AsilExe);
    BaslangicKaydiniSil('PrizmaStudio', EskiExe);
  end
  else if CurUninstallStep = usPostUninstall then AyarlariSor;
end;

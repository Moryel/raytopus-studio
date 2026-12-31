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
en.ConfirmUninstall=Remove %1 completely?%n%nYour settings, profiles, device definitions and logs will be deleted too. This cannot be undone.
tr.ConfirmUninstall=%1 tamamen kaldırılsın mı?%n%nAyarlarınız, profilleriniz, cihaz tanımlarınız ve günlükler de silinir. Bu geri alınamaz.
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
en.LeftBehind=These could not be deleted because another program is using them. You can delete them yourself:
tr.LeftBehind=Bunlar başka bir program kullandığı için silinemedi. Kendiniz silebilirsiniz:
en.Installed=Raytopus Studio %1 is already installed
tr.Installed=Raytopus Studio %1 zaten kurulu
en.WhatToDo=What would you like to do?
tr.WhatToDo=Ne yapmak istiyorsunuz?
en.Repair=Repair: put all program files back, keep your settings
tr.Repair=Onar: bütün program dosyalarını yeniden kur, ayarlarım kalsın
en.Update=Update to %1, keep your settings
tr.Update=%1 sürümüne güncelle, ayarlarım kalsın
en.Remove=Uninstall Raytopus Studio
tr.Remove=Raytopus Studio'yu kaldır
en.NoUninstaller=The uninstaller is missing. Choose the first option to put the files back, then run this setup again and uninstall.
tr.NoUninstaller=Kaldırma programı eksik. İlk seçenekle dosyaları yerine koyun, sonra bu kurulumu yeniden açıp kaldırın.

[Tasks]
Name: "masaustu"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
Type: filesandordirs; Name: "{app}\net"; Check: DahaOnceKurulu
Type: filesandordirs; Name: "{app}\cihazlar"; Check: DahaOnceKurulu
Type: filesandordirs; Name: "{app}\lisanslar"; Check: DahaOnceKurulu
Type: filesandordirs; Name: "{app}\urunler"; Check: DahaOnceKurulu
Type: files; Name: "{autoprograms}\{#EskiAd}.lnk"; Check: EskiAdlaKurulu
Type: files; Name: "{autodesktop}\{#EskiAd}.lnk"; Check: EskiAdlaKurulu
; en sonda, üsttekiler eski sürümü bu dosyadan tanıyor
Type: files; Name: "{app}\PrizmaStudio.*"; Check: EskiAdlaKurulu

[UninstallDelete]
Type: files; Name: "{app}\dil.txt"
Type: filesandordirs; Name: "{app}\net"
Type: filesandordirs; Name: "{app}\cihazlar"
Type: filesandordirs; Name: "{app}\lisanslar"
Type: filesandordirs; Name: "{app}\urunler"

[Files]
; sdk: Corsair'in dosyası, dağıtma izni kesinleşmedi
Source: "{#Uygulama}\*"; Excludes: "\sdk,*.pdb"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "{#Net}\*"; DestDir: "{app}\net"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#Ad}"; Filename: "{app}\{#Exe}"
Name: "{autodesktop}\{#Ad}"; Filename: "{app}\{#Exe}"; Tasks: masaustu

[Run]
Filename: "{app}\{#Exe}"; Description: "{cm:LaunchProgram,{#Ad}}"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{app}\{#Exe}"; Flags: nowait runasoriginaluser; Check: Guncelleme

[Code]
const
  KaldirmaAnahtari = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{E01F4A26-EF26-45BF-84D3-C26FA9B7E20E}_is1';

var
  Secim: TInputOptionWizardPage;
  Kaldiriliyor: Boolean;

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

{ Raytopus'un kendi başlattığı kurulum }
function Guncelleme: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:update|0}') = '1');
end;

function DahaOnceKurulu: Boolean;
begin
  Result := FileExists(AsilExe) or EskiAdlaKurulu or FileExists(ExpandConstant('{app}\unins000.exe'));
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

{ silinemeyeni listeye ekler }
procedure KlasoruSil(Klasor: String; var Kalan: String);
var
  Deneme: Integer;
begin
  for Deneme := 1 to 10 do begin
    if not DirExists(Klasor) then Exit;
    if DelTree(Klasor, True, True, True) then Exit;
    Sleep(300);
  end;
  Kalan := Kalan + #13#10 + Klasor;
end;

procedure CokmeDosyalariniSil(Ad: String);
var
  Klasor: String;
  Bulunan: TFindRec;
begin
  Klasor := ExpandConstant('{localappdata}\CrashDumps\');
  if FindFirst(Klasor + Ad + '.*.dmp', Bulunan) then
    try
      repeat DeleteFile(Klasor + Bulunan.Name); until not FindNext(Bulunan);
    finally
      FindClose(Bulunan);
    end;
end;

{ Windows'un programın yolu için tuttuğu kayıtlar }
procedure WindowsKayitlariniSil(Deger, Dosya: String);
var
  Anahtar, Yol, Son, Komut: String;
  Adlar: TArrayOfString;
  I: Integer;
begin
  Anahtar := 'Software\Microsoft\Windows\CurrentVersion\';
  if not RegQueryStringValue(HKCU, Anahtar + 'Run', Deger, Komut) then
    RegDeleteValue(HKCU, Anahtar + 'Explorer\StartupApproved\Run', Deger);
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers', Dosya);
  Anahtar := 'Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache';
  RegDeleteValue(HKCU, Anahtar, Dosya + '.FriendlyAppName');
  RegDeleteValue(HKCU, Anahtar, Dosya + '.ApplicationCompany');
  { tepsi simgesinin ayarı; yolun başı klasör numarası olabiliyor }
  Anahtar := 'Control Panel\NotifyIconSettings';
  Son := Lowercase('\' + ExtractFileName(ExtractFileDir(Dosya)) + '\' + ExtractFileName(Dosya));
  if RegGetSubkeyNames(HKCU, Anahtar, Adlar) then
    for I := 0 to GetArrayLength(Adlar) - 1 do
      if RegQueryStringValue(HKCU, Anahtar + '\' + Adlar[I], 'ExecutablePath', Yol) and (Pos(Son, Lowercase(Yol)) > 0) then
        RegDeleteKeyIncludingSubkeys(HKCU, Anahtar + '\' + Adlar[I]);
end;

{ sessiz kaldırmada ayarlar kalır, kimseye sorulmadı }
procedure IzleriSil;
var
  Kalan: String;
begin
  WindowsKayitlariniSil('RaytopusStudio', AsilExe);
  WindowsKayitlariniSil('PrizmaStudio', EskiExe);
  if UninstallSilent then Exit;
  Kalan := '';
  KlasoruSil(ExpandConstant('{%USERPROFILE}\.raytopus'), Kalan);
  KlasoruSil(ExpandConstant('{%USERPROFILE}\.prizma'), Kalan);
  KlasoruSil(ExpandConstant('{userappdata}\PrizmaStudio'), Kalan);
  CokmeDosyalariniSil('{#Exe}');
  CokmeDosyalariniSil('{#EskiExe}');
  { kullanıcı programı başka dosyaların da olduğu bir klasöre kurmuş olabilir }
  if (CompareText(ExtractFileName(ExpandConstant('{app}')), '{#Ad}') = 0) or (CompareText(ExtractFileName(ExpandConstant('{app}')), '{#EskiAd}') = 0) then
    KlasoruSil(ExpandConstant('{app}'), Kalan);
  if Kalan <> '' then SuppressibleMsgBox(CustomMessage('LeftBehind') + #13#10 + Kalan, mbInformation, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then begin
    SogutmayiGeriVer;
    BaslangicKaydiniSil('RaytopusStudio', AsilExe);
    BaslangicKaydiniSil('PrizmaStudio', EskiExe);
  end
  else if CurUninstallStep = usPostUninstall then IzleriSil;
end;

procedure InitializeWizard;
var
  Kurulu: String;
begin
  if not RegQueryStringValue(HKA, KaldirmaAnahtari, 'DisplayVersion', Kurulu) then Exit;
  Secim := CreateInputOptionPage(wpWelcome, FmtMessage(CustomMessage('Installed'), [Kurulu]), CustomMessage('WhatToDo'), '', True, False);
  if Kurulu = '{#Surum}' then Secim.Add(CustomMessage('Repair'))
  else Secim.Add(FmtMessage(CustomMessage('Update'), ['{#Surum}']));
  Secim.Add(CustomMessage('Remove'));
  Secim.SelectedValueIndex := 0;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Kaldirici: String;
  Kod: Integer;
begin
  Result := True;
  if (Secim = nil) or (CurPageID <> Secim.ID) or (Secim.SelectedValueIndex <> 1) then Exit;
  Result := False;
  if RegQueryStringValue(HKA, KaldirmaAnahtari, 'UninstallString', Kaldirici) then Kaldirici := RemoveQuotes(Kaldirici);
  if not FileExists(Kaldirici) or not Exec(Kaldirici, '', '', SW_SHOWNORMAL, ewNoWait, Kod) then begin
    MsgBox(CustomMessage('NoUninstaller'), mbError, MB_OK);
    Exit;
  end;
  Kaldiriliyor := True;
  WizardForm.Close;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if Kaldiriliyor then Confirm := False;
end;

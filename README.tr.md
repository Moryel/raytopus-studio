<img src="images/logo.png" alt="Raytopus Studio" width="96">

# Raytopus Studio

Farklı markaların RGB ışığını, fanlarını ve ayarlarını tek yerden yöneten Windows programı. Cihazların masandaki yerleriyle tek tuvalde durur, efektler hepsinin üstünden akar.

[İndir](https://github.com/Moryel/raytopus-studio/releases/latest) · [English](README.md)

💬 [Discord topluluğuna katıl](https://discord.gg/6EbyyRP4E6)

> [!WARNING]
> Bu erken bir sürüm, şimdiye kadar tek bir bilgisayarda denendi. **Soğutma denetimini şimdilik açma:** fan, pompa ve ekran kartı sınırlarını değiştirmek gerçek donanımda denenmedi. Başlangıçta kapalı gelir, kapalıyken Raytopus yalnızca izler.

![Stüdyo'da cihazların üstünden akan efektler](images/demo.gif)

*Örnek kipte, örnek cihazlarla kaydedildi.*

## Neler yapıyor

- **Işık:** katmanlar, 34 efekt, kendi videon ya da GIF'in, ekran yansıtma, sese ve tuşa tepki, tuş tuş boyama.
- **Fare ve klavye ayarları:** modele göre DPI ve kademeleri, yoklama hızı, tekerlek, pil.
- **İzleme:** ekran kartı ve sıvı sıcaklığı, pompa ve fan hızı.
- **Soğutma denetimi:** başlangıçta kapalı, aşağıya bak.

Ücretsiz ve açık kaynak. Hesap istemez, reklam göstermez, senin ya da cihazların hakkında veri göndermez. Çekirdek sürücüsü kurmaz, yani hile korumalarının takılacağı türden bir sürücüsü yok.

## Güncellemeler

Raytopus günde bir kez GitHub'a daha yeni bir sürüm olup olmadığını sorar, varsa haber verir. İstekte yalnızca programın adı vardır; her site gibi GitHub da IP adresini görür. Denetlemeyi Ayarlar'dan kapatabilirsin.

Güncelle'ye basmadan hiçbir şey kurulmaz. Basınca Raytopus kurulumu indirir, GitHub'da yazan boyut ve SHA-256 ile karşılaştırır, güncellenir ve yeniden açılır. Bu, bozuk ya da değişmiş dosyayı yakalar ama dijital imzanın yerini tutmaz; kurulumun imzası henüz yok. 1.0.4 ve öncesinde bu özellik yoktur, elle güncellenir.

## MoodSync'ten Raytopus'a

Raytopus Studio, önceki projem [MoodSync](https://github.com/Moryel/MoodSync)'in devamı. MoodSync, ışıkları odaklanmana ve yorgunluğuna göre değiştiren küçük bir Python programıydı ve cihazlara ulaşmak için OpenRGB'ye ihtiyaç duyuyordu.

Geliştirme aşamasında farklı bir yoldan gittim. Yalnızca OpenRGB'nin üstüne kurmak yerine, cihazlarla kendisi konuşan, onları masadaki yerleriyle gösteren ve ayarlarını da yöneten tek bir program istedim. Raytopus böylece başlı başına bir Windows programı oldu. MoodSync'in odak ve mola özellikleri burada yok; onları istersen MoodSync hâlâ duruyor.

## Cihazlar

Bütün modellerin adı [tam cihaz listesinde](DEVICES.md) (İngilizce).

| Cihaz | Çalışan | Gerçeğinde denendi mi |
|---|---|---|
| ASUS ROG Strix B550-F Gaming | Işık ve ARGB girişi | Evet. Fan denetimi henüz değil |
| Corsair K65 Plus Wireless | Kabloyla ışık ve ses düğmesi, pil | Evet |
| Corsair Lighting Node Core, QL120 | Işık | Evet |
| Corsair Lighting Node Pro | Işık | Hayır |
| Corsair Vengeance RGB RT | iCUE açıkken ışık | Nota bak |
| Logitech MX Master 4 | DPI, tekerlek, titreşim, pil | Hayır |
| MSI RTX 4070 Ti Gaming X Trio | NVIDIA sürücüsü üzerinden ışık, sıcaklık | Evet. Fan ve güç sınırı henüz değil |
| NZXT Kraken 2023 | Pompa hızı ve sıvı sıcaklığı | Evet. Değiştirmek henüz değil |
| NZXT Kraken Z, 2023 Elite, 2024 Plus, 2024 Elite RGB | Yukarıdakiyle aynı | Hayır |
| Razer Basilisk V3 | Işık, DPI, yoklama hızı, tekerlek | Evet |
| Razer Cynosa Chroma, Firefly V2 | Işık | Evet |
| 91 Razer ürünü daha: BlackWidow, Huntsman, Ornata, DeathAdder, Viper, Naga, Mamba, Goliathus… ([tam liste](DEVICES.md#razer)) | Işık | Henüz değil |
| 55 SteelSeries ürünü: Apex, Aerox, Rival, Sensei, QCK Prism | Işık. 31 farede kabloyla, 6 kablosuz Aerox'ta alıcıyla DPI ve yoklama hızı; Aerox'larda pil de | Henüz değil |
| 38 Logitech G ürünü: G502, G203, G403, Pro, G512, G815, G915, G733, G560… | Kabloyla ışık | Henüz değil |
| 21 HyperX ürünü: Alloy, Pulsefire, QuadCast S, DuoCast | Işık | Henüz değil |
| 6 SinoWealth klavye: AULA F75, F87 Pro ve F99, Kreo Swarm, LEOBOG Hi75C Pro, Redragon K686 Eisa Pro | Kabloda ışık | Henüz değil |
| 26 ASUS ROG ve TUF fare: Gladius, Chakram, Pugio, Strix Impact, Keris, Spatha X, TUF M3 ve M5 | Kabloda ışık. 18'inde DPI ve yoklama hızı | Henüz değil |
| 23 ASUS ROG ve TUF klavye: Strix Scope, Scope II, Flare, Flare II, Azoth, Falchion, TUF K3 ve K7 | Kabloda ışık | Henüz değil |
| NZXT Hue 2, Hue 2 Ambient, Smart Device V2, RGB & Fan Controller, RGB & Fan Controller 2024, RGB Controller | Takılı fan ve şeritlerin ışığı | Henüz değil |
| Roccat ve Turtle Beach: Vulcan 100, 120, TKL, Pro, TKL Pro, II, II TKL, Pyro, Magma, Magma Mini, Kone Pro, Kone XP, Kone Aimo, Kone Aimo 16K, Burst Core, Burst Pro, Sense Aimo | Işık | Henüz değil |
| Cooler Master MM530, MM711, MM712, MM720, MM730 | Işık | Henüz değil |
| ASUS, Colorful, EVGA, Gainward, Galax, Gigabyte, MSI, Palit, PNY ve NVIDIA'dan 633 NVIDIA ekran kartı daha | NVIDIA sürücüsü üzerinden ışık | Henüz değil |
| Corsair MM700, MM800 RGB, ST100, Commander Pro, LS100, LT100, 1000D, SPEC OMEGA RGB | Işık | Henüz değil |

Not: Corsair bellekler iCUE üzerinden sürülür ve bu pakette olmayan bir Corsair dosyası ister; bu yüzden kurar kurmaz çalışmaz.

Razer ve Logitech'in öteki modelleri, ASUS anakartlar ve öteki NVIDIA kartlar da bildirdikleri ayarlarla tanınır. Zotac kartlar bilerek dışarıda: her rengi kalıcı hafızalarına kaydediyorlar. Bilgisayarında [OpenRGB](https://openrgb.org) kuruluysa Raytopus onun tanıdığı cihazları da kullanabilir. OpenRGB ayrı bir programdır, pakette yoktur.

Cihazın listede yoksa ya da listede olduğu hâlde yanmıyorsa Ayarlar › Hakkında › Test et ve raporla'yı aç. Cihazı test eder, önce senin okuyacağın bir rapor yazar ve GitHub formunu açar. Bir şey doğru çalışmıyorsa lütfen [bildir](https://github.com/Moryel/raytopus-studio/issues/new?template=problem.yml).

## Kurulum

Windows 10 (2004 ve sonrası) ya da Windows 11, 64 bit. Kurulum dosyasını [Releases](https://github.com/Moryel/raytopus-studio/releases/latest) sayfasından indirip çalıştır.

Dosyanın dijital imzası henüz yok, bu yüzden Windows "Bilgisayarınızı korudu" uyarısını gösterebilir. Sürüm sayfasında dosyanın SHA-256 değeri yazar; çalıştırmadan önce karşılaştırabilirsin:

```powershell
Get-FileHash .\RaytopusStudio-1.0.6-setup.exe
```

Akıllı Uygulama Denetimi açıksa Windows imzasız programı tamamen engeller. Raytopus için onu kapatma, imzalı sürümü bekle.

Öteki ışık programlarını kapat ya da Raytopus'un onlar açıkken duraklamasına izin ver: aynı cihaza iki program yazınca ışık titrer.

## Soğutma denetimi

Fan, pompa ve ekran kartı sınırları sen açana kadar kapalıdır. Kapalıyken kararı eskisi gibi bilgisayar verir, Raytopus yalnızca izler. Bu bölüm yeni ve **gerçek fan ve pompada henüz denenmedi**. Açarsan sıcaklıkları izle.

## Teşekkürler

Raytopus bu projeler olmasa ortaya çıkmazdı.

**Öğrendiklerim:** açık kaynak kodları, cihazların hangi komutları anladığını gösteriyor. Onlardan kod kopyalanmadı.

| Proje | Neye yardım etti | Lisans |
|---|---|---|
| [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) | Birçok markanın ışık protokolü; Raytopus onunla birlikte de çalışabiliyor | GPL 2 |
| [openrazer](https://github.com/openrazer/openrazer) | Razer cihazları | GPL 2 |
| [ckb-next](https://github.com/ckb-next/ckb-next) | Corsair klavyeler | GPL 2 |
| [OpenLinkHub](https://github.com/jurkovic-nikola/OpenLinkHub) | Corsair K65 Plus Wireless | GPL 3 |
| [Solaar](https://github.com/pwr-Solaar/Solaar) | Logitech cihazları | GPL 2 |
| [liquidctl](https://github.com/liquidctl/liquidctl) | NZXT Kraken soğutucular | GPL 3 |

**Programda kullanılanlar:** bazı sabitler ve veri yapıları, lisanslarına uyularak bu projelerden alındı.

| Proje | Kullanılan | Lisans |
|---|---|---|
| [CChromaEditor](https://github.com/razerofficial/CChromaEditor) | Razer Chroma sabitleri | MIT |
| [cue-sdk-python](https://github.com/CorsairOfficial/cue-sdk-python) | Corsair iCUE tanımları | MIT |
| [NVAPI](https://github.com/NVIDIA/nvapi) | NVIDIA ekran kartı tanımları | MIT |
| [nvapi-rs](https://github.com/arcnmx/nvapi-rs) | Güç ve sıcaklık sınırı tanımları | MIT |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | Ekran kartı fanı tanımları | MPL 2.0 |

Program, pakette gelen Microsoft [.NET](https://github.com/dotnet) üstünde çalışır; kurulumu [Inno Setup](https://jrsoftware.org/isinfo.php) ile hazırlandı. Lisans metinlerinin tamamı programla birlikte `lisanslar` klasörüne kurulur.

## Derleme

Windows ve [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) gerekir. İndirilecek NuGet paketi yok.

```powershell
dotnet build RaytopusTest
.\RaytopusTest\bin\Debug\RaytopusTest.exe
.\RaytopusStudio\bin\Debug\RaytopusStudio.exe
```

İkinci satır testleri çalıştırır, yanına bir şey yazma. Öteki kipler gerçek cihazlarla konuşur, bazıları cihaza yazar; kullanmadan önce kodunu oku.

`kurulum\paketle.ps1` kurulum dosyasını hazırlar, Inno Setup 6 ister. Corsair'in iCUE kitaplığı bu depoda yok; o olmadan iCUE desteği dışında her şey çalışır. Kullanmak için Corsair'in [SDK](https://github.com/CorsairOfficial/cue-sdk)'sındaki `iCUESDK.x64_2019.dll` dosyasını `RaytopusStudio\sdk` içine koy.

## Lisans

© 2026 Yüksel Özge. Raytopus Studio, [GNU Genel Kamu Lisansı](LICENSE)'nın 3. ya da (istersen) sonraki bir sürümüyle dağıtılan özgür yazılımdır. Hiçbir garantisi yoktur.

GPL'nin 7. maddesine göre ek izin: Raytopus Studio'yu Microsoft .NET, Corsair iCUE SDK, Razer Chroma SDK ve NVIDIA NVAPI ile birleştirip sonucu paylaşabilirsin; bu kitaplıkların GPL altında olmaması buna engel değildir.

`NvidiaFanTypes.cs` Mozilla Public License 2.0 altındadır. Öteki bölümlerin bildirimleri [THIRD-PARTY.txt](RaytopusStudio/lisanslar/THIRD-PARTY.txt) içinde.

Ürün ve marka adları sahiplerinindir, yalnızca uyumluluğu göstermek için geçer. Raytopus Studio'nun onlarla bağlantısı yoktur.

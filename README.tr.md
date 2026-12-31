<img src="images/logo.png" alt="Raytopus Studio" width="96">

# Raytopus Studio

Farklı markaların RGB ışığını, fanlarını ve ayarlarını tek yerden yöneten Windows programı. Cihazların masandaki yerleriyle tek tuvalde durur, efektler hepsinin üstünden akar.

[İndir](https://github.com/Moryel/raytopus-studio/releases/latest) · [English](README.md)

![Stüdyo](images/studio.png)

## Neler yapıyor

- **Işık:** katmanlar, 20 efekt, ekran yansıtma, sese ve tuşa tepki, tuş tuş boyama.
- **Fare ve klavye ayarları:** modele göre DPI ve kademeleri, yoklama hızı, tekerlek, pil.
- **İzleme:** ekran kartı ve sıvı sıcaklığı, pompa ve fan hızı.
- **Soğutma denetimi:** başlangıçta kapalı, aşağıya bak.

Ücretsiz. Hesap istemez, reklam göstermez, hiçbir yere bir şey göndermez. Çekirdek sürücüsü kurmaz, yani hile korumalarının takılacağı türden bir sürücüsü yok.

## MoodSync'ten Raytopus'a

Raytopus Studio, önceki projem [MoodSync](https://github.com/Moryel/MoodSync)'in devamı. MoodSync, ışıkları odaklanmana ve yorgunluğuna göre değiştiren küçük bir Python programıydı ve cihazlara ulaşmak için OpenRGB'ye ihtiyaç duyuyordu.

Geliştirme aşamasında farklı bir yoldan gittim. Yalnızca OpenRGB'nin üstüne kurmak yerine, cihazlarla kendisi konuşan, onları masadaki yerleriyle gösteren ve ayarlarını da yöneten tek bir program istedim. Raytopus böylece başlı başına bir Windows programı oldu. MoodSync'in odak ve mola özellikleri burada yok; onları istersen MoodSync hâlâ duruyor.

## Cihazlar

| Cihaz | Çalışan | Gerçeğinde denendi mi |
|---|---|---|
| ASUS ROG Strix B550-F Gaming | Işık ve ARGB girişi | Evet. Fan denetimi henüz değil |
| Corsair K65 Plus Wireless | Kabloyla ışık ve ses düğmesi, pil | Evet |
| Corsair Lighting Node Core, QL120 | Işık | Evet |
| Corsair Lighting Node Pro | Işık | Hayır |
| Corsair Vengeance RGB RT | iCUE açıkken ışık | Nota bak |
| Logitech MX Master 4 | DPI, tekerlek, titreşim, pil | Hayır |
| MSI RTX 4070 Ti Gaming X Trio | Sıcaklık; OpenRGB üzerinden ışık | Evet. Fan ve güç sınırı henüz değil |
| NZXT Kraken 2023 | Pompa hızı ve sıvı sıcaklığı | Evet. Değiştirmek henüz değil |
| NZXT Kraken Z, 2023 Elite, 2024 Plus, 2024 Elite RGB | Yukarıdakiyle aynı | Hayır |
| Razer Basilisk V3 | Işık, DPI, yoklama hızı, tekerlek | Evet. Işık yalnızca Synapse açıkken |
| Razer Cynosa Chroma, Firefly V2 | Işık | Evet, Synapse açıkken |

Not: Corsair bellekler iCUE üzerinden sürülür ve bu pakette olmayan bir Corsair dosyası ister; bu yüzden kurar kurmaz çalışmaz.

Razer ve Logitech'in öteki modelleri, ASUS anakartlar ve NVIDIA kartlar da bildirdikleri ayarlarla tanınır. Bilgisayarında [OpenRGB](https://openrgb.org) kuruluysa Raytopus onun tanıdığı cihazları da kullanabilir. OpenRGB ayrı bir programdır, pakette yoktur.

Cihazın listede yoksa ya da tuhaf davranıyorsa lütfen [bildir](https://github.com/Moryel/raytopus-studio/issues/new?template=problem.yml).

## Kurulum

Windows 10 (2004 ve sonrası) ya da Windows 11, 64 bit. Kurulum dosyasını [Releases](https://github.com/Moryel/raytopus-studio/releases/latest) sayfasından indirip çalıştır.

Dosyanın dijital imzası henüz yok, bu yüzden Windows "Bilgisayarınızı korudu" uyarısını gösterebilir. Sürüm sayfasında dosyanın SHA-256 değeri yazar; çalıştırmadan önce karşılaştırabilirsin:

```powershell
Get-FileHash .\RaytopusStudio-1.0.2-setup.exe
```

Akıllı Uygulama Denetimi açıksa Windows imzasız programı tamamen engeller. Raytopus için onu kapatma, imzalı sürümü bekle.

Öteki ışık programlarını kapat ya da Raytopus'un onlar açıkken duraklamasına izin ver: aynı cihaza iki program yazınca ışık titrer.

## Soğutma denetimi

Fan, pompa ve ekran kartı sınırları sen açana kadar kapalıdır. Kapalıyken kararı eskisi gibi bilgisayar verir, Raytopus yalnızca izler. Bu bölüm yeni ve **gerçek fan ve pompada henüz denenmedi**. Açarsan sıcaklıkları izle.

## Koşullar

© 2026 Yüksel Özge. Kendi bilgisayarlarında ücretsiz kullanabilirsin; bkz. [KOSULLAR.txt](KOSULLAR.txt). Kaynak kodu yayınlanmadı.

Ürün ve marka adları sahiplerinindir, yalnızca uyumluluğu göstermek için geçer. Raytopus Studio'nun onlarla bağlantısı yoktur.

<img src="images/logo.png" alt="Raytopus Studio" width="96">

# Raytopus Studio

One Windows app for the RGB lighting, fans and settings of parts from different brands. Your devices sit on one canvas the way they sit on your desk, and effects flow across all of them.

[Download](https://github.com/Moryel/raytopus-studio/releases/latest) · [Türkçe](README.tr.md)

💬 [Join the community on Discord](https://discord.gg/6EbyyRP4E6)

> [!WARNING]
> This is an early version, tried on one PC so far. **Leave cooling control off for now:** changing fan, pump and graphics card limits has not been tried on real hardware. It is off by default, and while it is off Raytopus only watches.

![Effects flowing across the devices in the Studio](images/demo.gif)

*Recorded in demo mode with sample devices.*

## What it does

- **Lighting:** layers, 34 effects, your own video or GIF, screen mirroring, audio and key reactions, per-key painting.
- **Mouse and keyboard settings:** DPI and stages, polling rate, wheel, battery, depending on the model.
- **Monitoring:** graphics card and liquid temperature, pump and fan speed.
- **Cooling control:** off by default, see below.

It is free and open source, needs no account, shows no ads and sends no data about you or your devices. It installs no kernel driver, so there is nothing of that kind for anti-cheat software to object to.

## Updates

Once a day Raytopus asks GitHub whether there is a newer version and tells you if there is. The request only carries the name of the program; like any site, GitHub sees your IP address. You can turn the check off in Settings.

Nothing is installed until you click Update. Raytopus then downloads the setup, compares it with the size and SHA-256 that GitHub lists, updates and opens again. This catches a broken or changed download, but it is not a replacement for a digital signature, which the setup does not have yet. Versions up to 1.0.4 do not have this and are updated by hand.

## From MoodSync to Raytopus

Raytopus Studio is the continuation of my earlier project, [MoodSync](https://github.com/Moryel/MoodSync). MoodSync was a small Python program that changed the lights with your focus and tiredness, and it needed OpenRGB to reach the devices.

During development I went a different way. Instead of building only on OpenRGB, I wanted one app that talks to the devices itself, shows them where they sit on the desk and manages their settings too. So Raytopus became a Windows app of its own. MoodSync's focus and break features are not part of it; MoodSync is still there if you want those.

## Devices

Every model by name is in the [full device list](DEVICES.md).

| Device | What works | Tried on a real one |
|---|---|---|
| ASUS ROG Strix B550-F Gaming | Lighting and ARGB header | Yes. Fan control not yet |
| Corsair K65 Plus Wireless | Lighting and volume knob over the cable, battery | Yes |
| Corsair Lighting Node Core, QL120 | Lighting | Yes |
| Corsair Lighting Node Pro | Lighting | No |
| Corsair Vengeance RGB RT | Lighting while iCUE is open | See the note |
| Logitech MX Master 4 | DPI, wheel, haptics, battery | No |
| MSI RTX 4070 Ti Gaming X Trio | Lighting through the NVIDIA driver, temperature | Yes. Fan and power limits not yet |
| NZXT Kraken 2023 | Pump speed and liquid temperature | Yes. Changing them not yet |
| NZXT Kraken Z, 2023 Elite, 2024 Plus, 2024 Elite RGB | Same as above | No |
| Razer Basilisk V3 | Lighting, DPI, polling rate, wheel | Yes |
| Razer Cynosa Chroma, Firefly V2 | Lighting | Yes |
| 91 more Razer products: BlackWidow, Huntsman, Ornata, DeathAdder, Viper, Naga, Mamba, Goliathus… ([full list](DEVICES.md#razer)) | Lighting | Not yet |
| 55 SteelSeries products: Apex, Aerox, Rival, Sensei, QCK Prism | Lighting. DPI and polling rate on 31 mice over the cable, and with the battery on 6 wireless Aerox mice over the receiver | Not yet |
| 38 Logitech G products: G502, G203, G403, Pro, G512, G815, G915, G733, G560… | Lighting over the cable | Not yet |
| 21 HyperX products: Alloy, Pulsefire, QuadCast S, DuoCast | Lighting | Not yet |
| 6 SinoWealth keyboards: AULA F75, F87 Pro and F99, Kreo Swarm, LEOBOG Hi75C Pro, Redragon K686 Eisa Pro | Lighting over the cable | Not yet |
| 26 ASUS ROG and TUF mice: Gladius, Chakram, Pugio, Strix Impact, Keris, Spatha X, TUF M3 and M5 | Lighting over the cable. DPI and polling rate on 18 of them | Not yet |
| 23 ASUS ROG and TUF keyboards: Strix Scope, Scope II, Flare, Flare II, Azoth, Falchion, TUF K3 and K7 | Lighting over the cable | Not yet |
| NZXT Hue 2, Hue 2 Ambient, Smart Device V2, RGB & Fan Controller, RGB & Fan Controller 2024, RGB Controller | Lighting of the connected fans and strips | Not yet |
| Roccat and Turtle Beach: Vulcan 100, 120, TKL, Pro, TKL Pro, II, II TKL, Pyro, Magma, Magma Mini, Kone Pro, Kone XP, Kone Aimo, Kone Aimo 16K, Burst Core, Burst Pro, Sense Aimo | Lighting | Not yet |
| Cooler Master MM530, MM711, MM712, MM720, MM730 | Lighting | Not yet |
| 633 more NVIDIA graphics cards from ASUS, Colorful, EVGA, Gainward, Galax, Gigabyte, MSI, Palit, PNY and NVIDIA | Lighting through the NVIDIA driver | Not yet |
| Corsair MM700, MM800 RGB, ST100, Commander Pro, LS100, LT100, 1000D, SPEC OMEGA RGB | Lighting | Not yet |

The Razer lights were tried with Synapse open and with it closed.

Note: Corsair memory is controlled through iCUE and needs a Corsair file that is not in this download, so it does not work out of the box.

Other Razer and Logitech models, ASUS motherboards and other NVIDIA cards are recognized too, with whatever settings they report. Zotac cards are left out on purpose: they save every color to permanent memory. If you have [OpenRGB](https://openrgb.org) installed, Raytopus can also use the devices it knows. OpenRGB is a separate program and is not included.

If your device is missing or is listed but stays dark, open Settings › About › Test and report. It tests the device, writes a report you can read first and opens the GitHub form for you. If something does not work right, please [report it](https://github.com/Moryel/raytopus-studio/issues/new?template=problem.yml).

## Installing

Windows 10 (2004 or later) or Windows 11, 64-bit. Download the setup file from [Releases](https://github.com/Moryel/raytopus-studio/releases/latest) and run it.

The setup file is not digitally signed yet, so Windows may show "Windows protected your PC". The release page lists the file's SHA-256; you can compare it before you run the file:

```powershell
Get-FileHash .\RaytopusStudio-1.0.6-setup.exe
```

If Smart App Control is on, Windows blocks unsigned programs completely. Please don't turn it off for Raytopus; wait for a signed version.

Close other lighting programs, or let Raytopus pause for them: two programs writing to the same device make it flicker.

## Cooling control

Fan, pump and graphics card limits are off until you turn them on. While off, your PC decides as before and Raytopus only watches. This part is new and **has not been tried on real fans and pumps yet**. If you turn it on, keep an eye on the temperatures.

## Thanks

Raytopus would not exist without these projects.

**Learned from:** their open source code shows which commands the devices understand. No code was copied from them.

| Project | What it helped with | License |
|---|---|---|
| [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB) | Lighting protocols of several brands; Raytopus can also work together with it | GPL 2 |
| [openrazer](https://github.com/openrazer/openrazer) | Razer devices | GPL 2 |
| [ckb-next](https://github.com/ckb-next/ckb-next) | Corsair keyboards | GPL 2 |
| [OpenLinkHub](https://github.com/jurkovic-nikola/OpenLinkHub) | Corsair K65 Plus Wireless | GPL 3 |
| [Solaar](https://github.com/pwr-Solaar/Solaar) | Logitech devices | GPL 2 |
| [liquidctl](https://github.com/liquidctl/liquidctl) | NZXT Kraken coolers | GPL 3 |

**Used in the program:** some constants and data layouts come from these projects, under their licenses.

| Project | What is used | License |
|---|---|---|
| [CChromaEditor](https://github.com/razerofficial/CChromaEditor) | Razer Chroma constants | MIT |
| [cue-sdk-python](https://github.com/CorsairOfficial/cue-sdk-python) | Corsair iCUE definitions | MIT |
| [NVAPI](https://github.com/NVIDIA/nvapi) | NVIDIA graphics card definitions | MIT |
| [nvapi-rs](https://github.com/arcnmx/nvapi-rs) | Power and temperature limit definitions | MIT |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | Graphics card fan definitions | MPL 2.0 |

The program runs on Microsoft [.NET](https://github.com/dotnet), which is included, and the setup is made with [Inno Setup](https://jrsoftware.org/isinfo.php). The full license texts are installed with the program, in the `lisanslar` folder.

## Building

You need Windows and the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0). There are no NuGet packages to fetch.

```powershell
dotnet build RaytopusTest
.\RaytopusTest\bin\Debug\RaytopusTest.exe
.\RaytopusStudio\bin\Debug\RaytopusStudio.exe
```

The second line runs the tests without arguments. Its other modes talk to real devices, some of them write to them, so read the code before you use one.

`kurulum\paketle.ps1` builds the setup file and needs Inno Setup 6. Corsair's iCUE library is not in this repository; without it everything except iCUE support works. To use it, put `iCUESDK.x64_2019.dll` from Corsair's [SDK](https://github.com/CorsairOfficial/cue-sdk) in `RaytopusStudio\sdk`.

Code comments and test names are in Turkish.

## License

© 2026 Yüksel Özge. Raytopus Studio is free software under the [GNU General Public License](LICENSE), version 3 or (at your option) any later version. It comes without any warranty.

Additional permission under section 7 of the GPL: you may combine Raytopus Studio with the Microsoft .NET runtime, the Corsair iCUE SDK, the Razer Chroma SDK and NVIDIA's NVAPI, and share the result, even though those libraries are not under the GPL.

`NvidiaFanTypes.cs` is under the Mozilla Public License 2.0. Notices for the other parts are in [THIRD-PARTY.txt](RaytopusStudio/lisanslar/THIRD-PARTY.txt).

Product and brand names belong to their owners and are used only to show compatibility. Raytopus Studio is not affiliated with them.

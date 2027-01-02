# VoltForge

A friendly all-in-one app for tuning and watching a Windows gaming PC, in plain words.

![Temps and power page](docs/temps-page.png)

## What it does

- **Watch**: temperatures, power and fans, with only the readings you choose. Game sessions are recorded with FPS, and an overlay shows FPS, a frame graph and more while you play.
- **Understand**: a problem log with the readings just before each crash, and a crash detective that shows what your crashes share.
- **Tune**: fan curves, NVIDIA cards, NVIDIA game settings, CPU modes, and AMD Curve Optimizer with an auto tune for each core.
- **Check**: stress tests that check every answer, and a before-and-after measurement with a clear verdict.
- **Look after**: BIOS updates and profiles, drivers, startup apps, and drive health.

![CPU tuning page](docs/cpu-tuning.png)

![Overlay page](docs/overlay-page.png)

![Before and after](docs/before-after.png)

## What works where

| Part | Works with |
|---|---|
| CPU undervolt and auto tune | Desktop Ryzen 5000, 7000 and 9000 |
| GPU tuning and game settings | NVIDIA cards |
| CPU temperatures | Ryzen |
| BIOS update help | Gigabyte, ASUS, MSI and ASRock boards |
| The rest | Any PC with 64-bit Windows 10 or 11 |

It was made on a Ryzen 7 9800X3D with an RTX 5080. It has also been tested on a real AM4 PC.

## Get it

Download `VoltForge.zip` from [Releases](https://github.com/jon012198/VoltForge/releases), unpack all of it into one folder and open `VoltForge.exe`. Nothing is installed. The first time, a short tour shows you around and asks how the app should open: normally, or always as administrator.

![The tour on the Fans page](docs/tour.png)

**Warning:** Windows Defender might flag VoltForge, but it should not. It flagged version 2.0 at first, and we believe that was a false alarm. Microsoft closed our report on 2.0 on December 26, 2026: their scanners find nothing in it, though they gave no formal verdict. Our own Defender scan of version 2.6 found no threats. If Defender does stop the app on your PC, do not turn Defender off for it. Please [tell us](https://github.com/jon012198/VoltForge/issues) instead.

The app is not signed, so Windows may warn that it does not know it. CPU readings and the undervolt also need the free [PawnIO](https://pawnio.eu) driver. The app offers to get it and asks first.

## Before you tune

Undervolting and overclocking can crash a PC, lose unsaved work, and affect your warranty. Save your work first. You use VoltForge at your own risk: it comes without any warranty.

## Privacy

No account and no tracking. Your readings, settings and logs stay on your PC, in a folder that OneDrive does not copy. The app goes online for things you choose, such as BIOS and driver lookups, and once a day to ask GitHub for the newest version number. You can turn that off in Settings.

## Build it

Run `source/build.ps1` in PowerShell. It uses the C# compiler that comes with Windows and needs nothing else. GitHub also builds every change by itself, see the Actions page.

## License

GNU General Public License, version 3 or later. See [LICENSE](LICENSE). The work of others in it is listed in [THIRD-PARTY-NOTICES](licenses/THIRD-PARTY-NOTICES.txt), including [ZenStates-Core](https://github.com/irusanov/ZenStates-Core) by irusanov.

VoltForge is not made, approved or supported by AMD, NVIDIA, Intel, Microsoft, ASUS, Gigabyte, MSI, ASRock or any other company named here. Product names and trademarks belong to their owners.

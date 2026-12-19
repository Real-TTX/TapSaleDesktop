# The entry of TapSale in MatLauncher

Everything MatLauncher's `src/MatLauncher.Core/Business/AppCatalog.cs` needs. MatLauncher's copy of the MatCloud contract has to be **1.39.0** or newer (`CloudApps.TapSale`), so
that its sign-in goes along (`CloudHandoff`, app id `tapsale`; TapSale fetches it at its first start while it has no MatCloud connection).

| | |
|---|---|
| Launcher id | `tapsale` |
| Name | TapSale |
| Repository | `Real-TTX/TapSaleDesktop` |
| Manifest | `tapsale-update.json` in the rolling releases `release-channel` / `nightly-channel` |
| Windows | `TapSaleSetup.exe` (the program itself), installed `TapSale.exe` in `%LOCALAPPDATA%\Programs\TapSale`, uninstall key `TapSale`, process `TapSale` |
| Quiet install | `--update` (installs or updates without a window and starts TapSale in the tray); options as in `installer.json` |
| macOS | `TapSale.app`, bundle `info.schmoldt.tapsale.desktop`, `TapSale-macOS-arm64.zip` / `-x64.zip`, process `TapSale` |
| Install options (`installer.json`) | desktop shortcut on, autostart on, automatic updates on, minimize to tray on, no file types |
| Features | Cloud |
| Accent | `#167D6D` |
| Logo for `Assets/apps/tapsale.png` | `branding/png/tapsale-256.png` (or `node tools/icon-system/render.mjs TapSale --png tile 256 …` in Matthix.Apps) |
| Kind of app | web-first product with a desktop client, like MatDo: its server is `Real-TTX/TapSale` |

```csharp
new ThixApp
{
    Id = "tapsale",
    ShortName = "tapsale",
    CloudApp = CloudApps.TapSale,
    Features = [AppFeature.Cloud],
    Name = "TapSale",
    Tagline = "Die Kasse für Vereine und Veranstaltungen",
    Description = "Produkte antippen, kassieren, Rückgeld sehen: die Kasse für Sommerfest, Vereinsheim und Basar, für Finger und Tastatur und " +
                  "im Vollbild für eine feste Theke. Bezahlen mit Ziffernblock, Scheinen und „Passend“, Pfand und Pfandrückgabe, Belege auf jedem Drucker, Barcode-Scanner, Steuersätze, Schichten mit " +
                  "gezähltem Geld und Differenz. Verkaufslisten mit Kategorien, Farben, Symbolen und Bildern, Verkäufe mit Storno und " +
                  "CSV-Export, die Auswertung nach Produkt, Tag, Person, Steuersatz und Schicht. Ein Verkauf liegt immer zuerst auf dem Computer, auch " +
                  "ohne Internet. Ganz ohne Konto auf diesem Computer, oder in MatCloud bzw. auf einem eigenen TapSale-Server auf allen " +
                  "Geräten und mit anderen geteilt, als Verkäufer oder Verwalter. Wer in Deutschland seine Einnahmen für die Steuer " +
                  "aufzeichnen muss, darf Barverkäufe nur mit einer Kasse erfassen, die eine zertifizierte technische Sicherheitseinrichtung (TSE) hat (§ 146a AO). " +
                  "TapSale hat selbst keine; eine Verkaufsliste in MatCloud oder auf einem Server lässt sich mit der Cloud-TSE von fiskaly verbinden, bisher nur mit " +
                  "Testgeräten. Bis sich das ändert, darf TapSale für solche Einnahmen nicht benutzt werden. Andere Länder haben eigene Regeln.",
    Icon = "calculator",
    Repository = "Real-TTX/TapSaleDesktop",
    Feed = FeedKind.ChannelManifest,
    ManifestFileName = "tapsale-update.json",
    WindowsExecutable = "TapSale.exe",
    WindowsUninstallKey = "TapSale",
    // TapSaleSetup.exe (the program itself) --update installs or updates without a window and starts TapSale in the tray.
    WindowsQuietInstallArguments = "--update",
    MacBundleName = "TapSale.app",
    MacBundleId = "info.schmoldt.tapsale.desktop",
    Screenshots =
    [
        new AppScreenshot("till-order-light.png", "Die Kasse: Produkte antippen, rechts die Bestellung"),
        new AppScreenshot("till-payment-light.png", "Bezahlen mit Ziffernblock, Scheinen und Rückgeld"),
        new AppScreenshot("till-fullscreen-light.png", "Vollbild für eine feste Theke"),
        new AppScreenshot("till-shift-close-light.png", "Schicht schließen: Soll, gezähltes Geld und Differenz"),
        new AppScreenshot("report-light.png", "Auswertung nach Produkt, Tag, Person und Schicht"),
        new AppScreenshot("list-products-light.png", "Produkte einer Verkaufsliste, sortiert durch Ziehen"),
        new AppScreenshot("list-share-light.png", "Teilen mit Verkäufern und Verwaltern"),
        new AppScreenshot("settings-connections-light.png", "Dieser Computer, MatCloud und Server zugleich"),
    ],
},
```

Every picture is in `docs/images` in light and dark (`-dark.png`), 1280 × 840 (the full screen 1366 × 768).

**Check in the catalogue:** `Icon` is a name of the MatDesktop sprite; `calculator` is in 0.6.1. `ShortName` is the id of the MatCloud app without a prefix; for TapSale the app id is
the name itself.

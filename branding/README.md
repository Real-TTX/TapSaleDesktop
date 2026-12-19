# TapSale – Logo

Eine Kasse mit Display und Tasten, eine Taste wird angetippt; dahinter der Bon. Petrolfarbene Kachel im Icon-System von Matthix.Apps (`docs/ICONS.md`, Eintrag
`TapSale`). Das Zeichen gehört dem Produkt (Repository TapSale); hier wird es nur gerendert, nie gezeichnet.

| Farbe | Wert | Einsatz |
|---|---|---|
| Akzent | **#167D6D** | App-Akzent |
| Kachel-Verlauf | **#59A791 → #076A5C** | Kachel |
| Papier | **#FFFFFF → #E5F4F0** | die Kasse |
| Tinte | **#075A4E** | Display und Tasten |

| Datei | Einsatz |
|---|---|
| `icon.svg` | App-Icon (Windows-.ico, macOS-.icns), Fenster, Setup, Über-Seite, MatLauncher |
| `icon-bleed.svg` | randlos, für runde Masken: `png/tapsale-cloud-*.png` |
| `logo-tray.svg` | einfarbig ohne Kachel: macOS-Menüleiste (Template-Bild, das System färbt es). Die einzige Datei, die hier gezeichnet ist |
| `logo-full.svg` | Icon und Wortmarke „Tap**Sale**“ |

`png/`: `tapsale-{16…1024}.png` (Kachel), `tapsale-mac-*.png` (mit Apples Rand; `scripts/package-macos.sh` baut daraus das `.icns`), `tapsale-cloud-*.png`,
`tapsale-full.png`, `tapsale-tray-44.png`. `src/TapSale/Assets/`: `tapsale.ico`, `tray-windows.ico`, `tray-macos.png`, `logo-256.png`, `logo-64.png`.

Neu erzeugen (resvg, kein Browser; Matthix.Apps als Nachbarordner, dort in `tools/icon-system` einmal `npm install`):

```
node tools/icons/render.mjs
```

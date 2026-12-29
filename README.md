# TapSale für Windows, macOS und Linux

**Die Kasse für Vereine und Veranstaltungen** (C#, Avalonia mit MatDesktop): Produkte antippen, kassieren, Rückgeld sehen. Auf diesem Computer ganz
ohne Konto, in **MatCloud** oder auf einem **eigenen Server**, allein oder mit anderen. Ein Verkauf liegt immer zuerst auf dem Computer und wird
übertragen, sobald es geht; ohne Internet wird genauso verkauft wie mit.

![Die Kasse: links die Produkte als Kacheln mit den Kategorien als Filter, rechts die Bestellung mit Summe und „Kassieren“](docs/images/till-order-light.png)

> **Deutschland:** Wer seine Einnahmen für die Steuer aufzeichnen muss, darf Barverkäufe nur mit einer Kasse erfassen, die eine zertifizierte technische
> Sicherheitseinrichtung (TSE) hat (§ 146a AO). TapSale hat selbst keine. Eine Verkaufsliste in MatCloud oder auf einem Server lässt sich dort im Browser mit der Cloud-TSE
> von fiskaly verbinden, bisher nur mit Testgeräten: Bis sich das ändert, darf TapSale für solche Einnahmen nicht benutzt werden. Andere Länder haben eigene Regeln.

## Varianten

| Variante | Repository |
|---|---|
| Der Server mit der Web-App (und das Modul für MatCloud) | [Real-TTX/TapSale](https://github.com/Real-TTX/TapSale) |
| **Windows und macOS** | dieses Repository |
| iPhone und iPad | TapSaleMobile |

Alle sprechen dieselbe [App-API](https://github.com/Real-TTX/TapSale/blob/main/docs/APP-API.md) und rechnen mit derselben Domain (`TapSale.Domain`).

## Was TapSale kann

- **Die Kasse** für Finger und Tastatur: große Kacheln oder eine Liste, Kategorien als Filter, als Abschnitte oder nacheinander, Suche. Rechts die
  Bestellung mit + und −, Zurücksetzen mit Rückfrage.
- Jede Verkaufsliste hat ihre **Währung** (148 zur Auswahl, mit ihren Nachkommastellen); Beträge zweier Währungen werden nie addiert
- **Bezahlen** mit eigenem Ziffernblock, den Scheinen der Währung (5/10/20/50 €) und „Passend“; das Rückgeld bleibt groß stehen, bis der Nächste dran ist. Kommt mehr Pfand zurück,
  als gekauft wird, sagt TapSale, was auszuzahlen ist. Ein Doppeltipp bucht einmal.
- **Belege drucken:** auf jedem Drucker des Computers, auch auf einem Bondrucker mit seinem Treiber (Rolle 80 oder 58 mm) – mit einem Knopf nach dem Verkauf, mit Strg+P, später aus
  den Verkäufen oder nach jedem Verkauf von selbst. Was oben und unten steht, legst du an der Verkaufsliste fest.
- **TSE:** Hat eine Verkaufsliste eine (eingerichtet wird sie im Browser), signiert sie jeden Verkauf. Der Beleg öffnet sich von selbst und trägt Signatur und QR-Code; ist die TSE
  nicht erreichbar, geht es nach höchstens sechs Sekunden ohne weiter, und der Beleg sagt es.
- **Barcode-Scanner** (USB oder Bluetooth, wie eine Tastatur): Ein Scan legt das Produkt in die Bestellung. Kennt die Liste den Code nicht, bietet TapSale an, das Produkt anzulegen.
- **Steuersätze** je Produkt: die enthaltene Steuer steht auf dem Beleg, in der Auswertung und im CSV. TapSale schlägt von sich aus keinen vor; wer keine Umsatzsteuer ausweist
  (Kleinunternehmer), lässt das Feld leer.
- **Kassenschicht:** mit gezähltem Wechselgeld öffnen, beim Schließen das Soll, das Gezählte und die Differenz. Eine eigene Seite zeigt die laufende und alle früheren Schichten, jede mit
  Auswertung, ihren Verkäufen und CSV-Export.
- **Vollbild** (F11) für eine feste Theke.
- **Verkaufslisten:** was an einem Stand oder auf einem Fest verkauft wird. Produkte mit Name, Preis (Komma oder Punkt), Steuersatz, Barcode, Pfand und Pfandrückgabe, Kategorie,
  Farbe, Symbol oder Bild; sortieren durch Ziehen; duplizieren fürs nächste Jahr; archivieren.
- **Teilen:** Verkäufer verkaufen und sehen ihre eigenen Verkäufe, Verwalter ändern auch Produkte, stornieren und sehen alles. Was eine Rolle nicht darf,
  wird nicht angeboten.
- **Verkäufe** mit Filter nach Tagen, Person, Produkt, Schicht und Text, Beleg zum Drucken und Kopieren, Storno, CSV-Export. **Auswertung** nach Produkt, Tag, Person, Steuersatz und Schicht,
  auch offline, mit denselben Zahlen wie auf dem Server.
- **Mehrere Verbindungen zugleich:** „Dieser Computer“, MatCloud und beliebig viele Server. Eine Liste dieses Computers zieht mit „Übertragen nach …“
  um, mit allen Verkäufen und Schichten.
- **Nichts geht verloren:** Ein Verkauf ist auf der Platte, bevor der Dialog zugeht. Was ein Server nicht annimmt, steht mit dem Grund unter „Nicht
  übertragen“ und kann erneut gesendet oder exportiert werden.
- Deutsch und Englisch, hell und dunkel. Lebt im Infobereich bzw. in der Menüleiste und aktualisiert sich selbst, nie während verkauft wird.

## Bilder

| Bezahlen | Rückgeld |
|---|---|
| ![Bestellung, gegebener Betrag, Ziffernblock und Rückgeld](docs/images/till-payment-light.png) | ![Nach dem Verkauf steht das Rückgeld groß in der leeren Bestellung](docs/images/till-change-dark.png) |

| Vollbild | Abschnitte |
|---|---|
| ![Nur die Kasse füllt den Bildschirm](docs/images/till-fullscreen-dark.png) | ![Jede Kategorie mit ihren Produkten](docs/images/till-sections-light.png) |

| Auswertung | Verkäufe |
|---|---|
| ![Einnahmen, Verkäufe, Schnitt und die Produkte](docs/images/report-light.png) | ![Die Verkäufe mit Filtern und Zustand](docs/images/sales-dark.png) |

| Kassenschicht | Eine Schicht |
|---|---|
| ![Die laufende Schicht und alle früheren mit Soll, Gezähltem und Differenz](docs/images/shifts-light.png) | ![Die Kasse und die Zahlen einer Schicht](docs/images/shift-dark.png) |

| Produkte einer Liste | Teilen |
|---|---|
| ![Produkte mit Kategorie, Art und Preis, sortierbar durch Ziehen](docs/images/list-products-light.png) | ![Personen mit ihren Rollen](docs/images/list-share-dark.png) |

| Schicht schließen | Verbindungen |
|---|---|
| ![Soll, gezähltes Geld und Differenz](docs/images/till-shift-close-light.png) | ![MatCloud, ein Server und dieser Computer](docs/images/settings-connections-light.png) |

| Beleg einer Liste | Drucken |
|---|---|
| ![Was oben und unten auf dem Beleg steht, daneben der Beleg](docs/images/list-receipt-light.png) | ![Drucker, Papier und automatisches Drucken](docs/images/settings-receipts-dark.png) |

## Installieren

- **MatLauncher** (empfohlen) installiert TapSale und hält es aktuell; seine Anmeldung bei MatCloud geht mit.
- **Windows:** `TapSaleSetup.exe` aus dem [Release-Kanal](../../releases/tag/release-channel) starten. Ohne Administratorrechte, für dein Benutzerkonto.
- **macOS:** `TapSale-macOS-arm64.dmg` (Apple Silicon) bzw. `-x64.dmg` (Intel) öffnen und TapSale in „Programme“ ziehen. Beim ersten Start: Rechtsklick ›
  Öffnen (die App ist ohne Apple-Zertifikat signiert).
- **Linux** (x64): `TapSale-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.

Für Administratoren: `TapSaleSetup.exe --quiet [--desktop-shortcut=yes|no] [--autostart=yes|no] [--automatic-updates=yes|no] [--minimize-to-tray=yes|no] [--start]`,
`--update`, `--configure`, `--uninstall --quiet`. Richtlinien (Windows: `HKLM\SOFTWARE\Policies\TapSale`, DWORD 1; macOS: Konfigurationsprofil für
`info.schmoldt.tapsale.desktop`): `LockConfiguration`, `DisableCloud`, `DisableServer`, `DisableUpdates`, `DisableDelete`.

## Tasten

| Taste | |
|---|---|
| F2 | Kassieren |
| Eingabe | Im Bezahlen: abschließen. Ohne Betrag heißt es „Passend“ |
| 0 … 9 , | Im Bezahlen: der gegebene Betrag |
| F3, Strg+F | Produkt suchen; du kannst auch einfach lostippen. Eingabe nimmt den ersten Treffer |
| + − | Eins mehr oder weniger vom zuletzt gewählten Produkt |
| Strg+Entf | Bestellung zurücksetzen |
| Strg+P | Beleg des letzten Verkaufs drucken |
| Scanner | Ein gescannter Barcode legt sein Produkt in die Bestellung |
| F4 | Schicht öffnen oder schließen |
| F11 | Vollbild ein und aus |
| Esc | Zurück, Dialog schließen |
| Strg+1 … 5 | Kasse, Verkäufe, Auswertung, Verkaufslisten, Kassenschicht |
| Strg+L | Verkaufsliste wechseln |
| F1 · Strg+, · Strg+B · F5 | Tasten anzeigen · Einstellungen · Menü einklappen · jetzt abgleichen |

Auf dem Mac ⌘ statt Strg. In der App stehen sie unter Einstellungen › Kasse.

## Entwickeln

.NET 10. Die Domain `TapSale.Domain` kommt als NuGet-Paket von GitHub Packages; dafür braucht ein Computer einmal ein Token mit `read:packages` in
`NUGET_AUTH_TOKEN` (siehe `nuget.config`).

```powershell
dotnet build TapSale.slnx
dotnet test TapSale.slnx
dotnet run --project src/TapSale                       # mit eigenen Daten: $env:TAPSALE_DATA_DIR = "C:\Temp\tapsale"
TapSale.exe --snapshot docs/images [--language en]     # zeichnet alle Bilder ohne Bildschirm
TapSale.exe --self-test report.txt                     # prüft das veröffentlichte Programm
```

Aufbau, Regeln und Entscheidungen: [CLAUDE.md](CLAUDE.md). Tests gegen einen echten Testserver: [docs/TESTING.md](docs/TESTING.md).

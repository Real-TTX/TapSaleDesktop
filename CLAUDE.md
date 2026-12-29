# CLAUDE.md

Guidance for working in this repository. Keep it in sync with the code: update it whenever architecture, interfaces or conventions change.

## What TapSale Desktop is

**TapSale** for Windows, macOS and Linux: the till (cash register) for clubs and events. The product is TapSale (repository `Real-TTX/TapSale`: server, web app, the
module for MatCloud); this is its desktop app, TapSaleMobile the one for iPhone and iPad. All clients speak the same app API (TapSale `docs/APP-API.md`, the
binding contract; its "Clarifications" too) and compute with the same domain package. The concept: TapSale `docs/CONCEPT.md`; the faults of the old web till that
must not come back: TapSale `docs/REVIEW.md` (tests here name their number).

Stack: **.NET 10**, C#, **Avalonia 11.3** with **MatDesktop** (the desktop toolkit of MatDesign), SQLite (Microsoft.Data.Sqlite). Scaffolded from MatDo Desktop
(forms, tables, CI) with the newer setup, updater, tray and Keychain parts of ThixGit. The app follows MatDesign's rules DESK, TRAY, SETUP.

| | |
|---|---|
| Names | TapSale everywhere; "TapSale Desktop" only on the About page (Matthix.Apps docs/NAMING.md) |
| Accent | `#167D6D`, the mark is the till of the icon system (`branding/`) |
| Windows | `TapSale.exe` = its own setup `TapSaleSetup.exe`, `%LOCALAPPDATA%\Programs\TapSale`, uninstall key `TapSale` |
| macOS | `TapSale.app`, bundle `info.schmoldt.tapsale.desktop`, `TapSale-macOS-arm64/x64.dmg` and `.zip` |
| Launcher, MatCloud app id, server client id | `tapsale` (contract ≥ 1.39.0) |
| Update manifest | `tapsale-update.json` in the rolling releases `release-channel` (main) / `nightly-channel` (dev) |
| Data | `%LOCALAPPDATA%\TapSale` / `~/Library/Application Support/TapSale`: `tapsale.db`, `settings.json`, `logs/`, `updates/`; `TAPSALE_DATA_DIR` = another folder and instance |

## Build / run / test

- `dotnet build TapSale.slnx` – 0 warnings, 0 errors. On Windows the projects target `net10.0-windows10.0.19041.0`, elsewhere `net10.0`.
- `TapSale.Domain` comes from GitHub Packages (`nuget.config`, `NUGET_AUTH_TOKEN` with read:packages; CI uses its own token). Its version is
  `TapSaleDomainVersion` in `Directory.Build.props`; its namespaces are global usings there. Never copy its code: change it in TapSale, publish, raise.
- `dotnet test TapSale.slnx`: `tests/TapSale.Tests` (no UI) and `tests/TapSale.UiTests` (headless). No internet, no accounts, never the real settings, Keychain,
  registry or LaunchAgents. `FakeTapSale` is the app API in memory for both bases (own server and MatCloud), with switches for a lost answer, a refusal, no network …
  `LiveTests` run only with `TAPSALE_LIVE_URL` (docs/TESTING.md), else they are skipped.
- `TapSale.exe --snapshot <folder> [--language en]` draws every window (docs/images); a new page or dialog goes into `Snapshot.cs`. The UI tests draw the whole snapshot in
  German (light, dark) and once in English, where no German text may be left.
- `TapSale.exe --self-test <report>` checks the published, trimmed program; CI runs it.
- **Linux** (x86-64): `scripts/package-linux.sh` builds `TapSale-linux-x64.tar.gz` with its `install.sh` (no root,
  `~/.local/opt/TapSale`; the app's own values in `scripts/linux-app.conf`), `scripts/smoke-linux.sh` installs and starts it on an
  empty desktop in the CI job `linux`. It prints with CUPS. The three scripts and `LinuxApp.cs` are COPIES from MatLauncher
  (`tools/linux`; package, places and limits: its docs/LINUX.md): never edit them here, change them there and run `node
  tools/linux/copy.mjs ../TapSaleDesktop`.
- Icons: `node tools/icons/render.mjs` (Matthix.Apps as sibling; no browser).

## Map

```
src/TapSale.Core     (no UI)
  Models/            Connection (Local / MatCloud / Server), ListKey (connection + list), ListEntry (a list with what the role may), Outbox, RefusedEntry,
                     ConnectionStatus, AppSettings
  Infrastructure/    TapSaleStore (tapsale.db; one transaction per change), AppApiClient + ApiException (every call of the app API and what its failure
                     means for the outbox), TokenStore (DPAPI / MacKeychain), SettingsStore, AppPaths, AppInfo, AppClock, CoreLanguage, Log, ProblemReports
  Business/          static classes: ConnectionService (sign-in in the browser, MatLauncher's hand-over, disconnect), SyncService + ConnectionSync (a loop per
                     connection: send, take lists, read feeds, pictures, wait) + OutboxSender, ListService (lists, categories, products, pictures), Cart +
                     SaleDraft, SaleService, ShiftService, ReportService, RefusedService, MemberService (online only), TransferService, CashEntry, ProductColors,
                     AccessPolicy (policies and roles), SampleData, SettingsService, UpdateService, InstallService, InstallerOptions, AutostartService, MacAppBundle
                     FiscalTill (the till at a list with a security device, TSE), PrintService (the receipt of a sale on a printer), ScanReader (a scanner is a keyboard that types faster than a person)
  Printing/          IPrinterSystem: GdiPrinterSystem (Windows), CupsPrinterSystem (macOS, a PDF), SamplePrinterSystem (tests, pictures); IPrintSheet, PaperWidths
  MatCloud/          COPY of MatCloud's contract
src/TapSale          the app: App (start, single instance, setup, tray, notifications), MainWindow (title bar with the list chooser, MatNav, page host with history, keys),
                     TrayBehavior, UpdateCoordinator, SelfTest, Snapshot, Ui
  Controls/          ProductTile, ProductParts (mark, data colours, pictures), TileGrid, Keypad, OverlayHost + OverlayDialog, PaymentDialog, ShiftDialog, MembersPanel,
                     PeriodPicker, LookChoice, DataTable (rows can be dragged), PageFrame, FormFields, EntryList …
  Pages/             TillPage, SalesPage + SalePage, ShiftsPage, ReportPage (a second one of it is the page of one shift), ListsPage, ListForm, ProductForm + CategoryForm, RefusedPage, ConnectPage, SettingsPage, AboutPage
  Printing/          ReceiptSheet: the rows of the domain's `Receipt` drawn with Skia, for the printer, the PDF and the screen (Controls/PaperView)
  MatDesktop/        COPY of MatDesktop 0.6.7
```

## Rules

- **A sale is on the disk before the dialog closes** (`SaleService.Complete`): the sale and its outbox call in one transaction, `synchronous=FULL`. Nothing on the way to a
  sale waits for a network. The id is made when the payment opens (`Cart.Checkout`), so booking a draft twice is one sale.
- **One outbox per connection, in the order things happened.** Every change of something that lives at a host writes the store and the outbox in one transaction
  (`ListService.Enqueue`; "Dieser Computer" has none). `OutboxSender` sends strictly in order: network, 401, 408, 429, 5xx stop the run and keep the call; a refusal takes
  only that call out. Sales go in batches of at most 100 that follow each other.
- **A refused sale is never dropped**: it goes to "Nicht übertragen" (`RefusedEntry`), out of the numbers of the list, until the person sends it again (also without its
  shift), or removes it. Another refused call leaves a note, its local effect is undone and the host's state is read again.
- **Only TapSale can refuse.** A 4xx without `error` (MatCloud's guard, a proxy, another site) is `ApiFailure.NotAvailable`: `OutboxSender.EnsureIsAnswerAsync` asks `GET me` once, and
  the refusal counts only if TapSale answers there. 401 there signs out; anything else ends the run, the call stays and the status shows what was said.
- **A 2xx has to be the answer to that call**: `AppApiClient` checks the id of the record (`isAnswer`), an empty body where 204 is promised, a state for `GET lists`. The page of a
  hotel's network or a redirect to it is "unreachable" and takes nothing out of the outbox. A new call gets its check too.
- **The host's lists replace the local ones, except a list with a catalogue call still waiting.** Another role or scope, or a list that comes back, reads its feed from 0;
  all pages are read first and then replace what was there.
- **An outbox belongs to one person.** Signing in as somebody else makes another connection; 401 only marks the connection signed out.
- **Every permission check is in the business layer** (`AccessPolicy.EnsureMay`, `EnsureConnectionAllowed` …); the windows only leave out what is not allowed.
- **Never call a service inside `TapSaleStore.Write/Read`** (they open a transaction of their own): work on the `StoreSession`.
- Product versions: another name, price, kind or tax rate is a new `versionId` (`ListService.SaveProduct`); everything else keeps it. Every version stays in the store: a transfer replays them.
- The order at the till follows the list (`Cart.Follow`) – but not while it is being paid: the customer pays what they were told.
- **A list has one currency** (`ListEntry.Currency`): every amount names it (`Formats.Amount(cents, currency)`, `new CashEntry(currency)`), there is no default to forget. It is fixed
  once something was sold or counted (`ListService.CurrenciesOf`); a host without the feature `currency` gets lists in euros only (`Connection.CanCurrency`), also by a transfer.
- **Tax rates, barcodes and the texts of a receipt** (TapSale docs/APP-API.md "Tax, barcode, receipt"): nobody gets a tax rate they did not type – who owes no VAT owes it as soon as a
  receipt states one (§ 14c UStG); the form of a new product only proposes the rate of the product made last in that list (`ListService.RateForNew`). A product goes out with every field
  (`ListService.EnqueueProduct`: -1 and "" take away, a field left out would change nothing), the texts of a receipt only when they changed. A host without the features `tax`,
  `barcode`, `receipt` is not given them, also by a transfer or a copy (`ListService.Missing`).
- **A new field of a list, a product or a sale: raise `Connection.CurrentReads`.** The version before dropped it from what it kept, and the host answers 304 to its state. Until everything was
  read again (`IsOutdated`) the field is locked and a product says nothing about it; else this version would take "never read" for "none" and take it away at the host.
- **A scan never pays.** The window gives every character and the Enter to `ScanReader`; a code in the order adds its product, one that comes while the payment or the shift is open is
  forgotten: the amount typed before it comes back and its Enter completes nothing (`OverlayDialog.BeginScan`, `ForgetScan`).
- **A sale is booked before its receipt is printed**, and a printer without paper only leaves a message. The last line of a receipt says that there is no TSE (or that it is one for
  tests); it stays.
- **A list with a certified security device** (TSE, `ListEntry.IsFiscal`; TapSale docs/APP-API.md "Security device"): the host speaks to it, never this app, and it is set up in the
  browser. `FiscalTill.Follow` after every change of the order (begun with the first product, given up when it is emptied; `Cart.Sold` is neither), the sale has the id of the order.
  `PaymentDialog` books first, as always, then waits for the signature: at most `FiscalRules.Patience`, not without a network. No answer: `FiscalTill.GoOn` writes "Keine Verbindung zum
  Server" into the sale and its call, so the host never signs it afterwards. What the host answers later replaces it. Until the answer the stamp of a sale here is its beginning and
  `Waiting`. The receipt opens by itself there (`AppSettings.ShowsReceiptOf`): the law wants it handed out.
- Money only through the domain (`Money.TryParse`, `Money.Format`), totals through `SaleRules`, numbers of a report through `Report.Build`.
- Days count in the time zone of the connection's person (`Connection.Zone`).
- Tokens: `TokenStore` only, never in a log, a message or the outbox.
- UI: colours only from MatDesktop resources (`Use(…)`); the one exception are the colours people choose for products (`ProductParts.DataBrush`). Texts are pairs, German first:
  `T("Speichern", "Save")`, `F(…)`, `{mat:T …}`; tests hold it. Fixed words: Matthix.Apps docs/CONNECTIONS.md (Verbindungen, Dieser Computer, MatCloud, Server, Trennen);
  the container is the **Verkaufsliste** (sale list).
- A list page has the toolbar above and the actions below (positive to negative, delete apart); a form Speichern, Zurück, gap, Löschen. Errors at their field.
- An automatic update never restarts a till in use: not while a shift is open or an order is begun (`MainWindow.IsSelling`).
- The copies (MatDesktop, MatCloud) are never edited here: `node tools/matdesktop-copy.js <src/TapSale>` in MatDesign, `node ../MatCloud/tools/contract-copy.js src/TapSale.Core`.
- The About page says who in Germany needs a certified security device (TSE), that TapSale has none by itself, and that connecting one works with test devices only so far. Never that
  TapSale fulfils the law. Never again that it is "only an open cash drawer": an app that
  records cash sales is a till in the sense of § 146a AO (TapSale docs/REVIEW.md).
- Versions: release `<major>.<minor>.<build>-<date>` (main), nightly `nightly-<build>-<date>` (dev), local `local-<date>`.
- Git: branches `main` (release) and `dev` (nightly). Commits only under the owner's name: no co-author trailers, no assistant names.

## Decisions

- **Selling needs no shift.** With an open shift every sale of the person at that list goes into it.
- **"Kassenschicht" is a page of its own, as on the web** (`ShiftsPage`: the open shift, all before it), and each shift has a report, its sales (`SaleFilter.ShiftId`) and its CSV. Opening and
  closing stay the one dialog of the till; a shift just closed is shown whole, except in full screen (a counter stays at its till).
- **A shift the host refuses** (the same account has one open at another till, `shift_open`): in one transaction the shift goes from here, its closing is taken out of the outbox and
  its sales lose the `shiftId`, so they are booked without a shift instead of being refused one by one; a note under "Nicht übertragen" says so (`OutboxSender.ReleaseShift`, as on iOS).
  "Ohne Schicht senden" stays for a single sale the host refuses with `shift_unknown` (sold outside the time of its shift).
- **A list with one's own open shift is not archived here**; when somebody else archives it, the till stays open until that shift is closed (nothing is sold any more).
- **The tiles are made again only when the list itself changed** (`TillPage.Signature`): the sales of other tills must not replace a tile under a finger.
- **"Übertragen nach …"** asks the host to take the list first (`PUT lists/{id}`); only then everything moves in one transaction into the outbox of the target, every version
  of every product, shifts, sales and cancellations in the order of their moments.
- **Pictures** are made smaller before they are kept (640 px) and cached in the store; one that was chosen offline has an id of this computer until the host gave it its own.
- **The icons of products are the emoji of the domain's set** (`ProductIcons`), so every client shows the same; they are drawn with normal weight (bold glyphs lose their colours).
- **Tray standard** (13.12.2026): "Anwendung ins Tray minimieren" and the autostart are on by default; waiting sales are sent in the background.
- **Printing goes through the printers of the system** (a receipt printer with its driver), never raw ESC/POS: the driver knows the width and where to cut, and the same code prints on A4.
  The code is the family's (ThixPdf, ThixOffice), cut down to a receipt. `TAPSALE_PRINTS=<folder>` lets the UI tests print into files through GDI and as the PDF for CUPS.

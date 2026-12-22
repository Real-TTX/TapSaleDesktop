using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using MatCloud.Contract;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Core.Printing;

namespace TapSale;

/// <summary>
/// "TapSale.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could break silently: JSON of
/// settings, the update manifest, MatCloud's contract and TapSale's app API (a sign-in, a round of the sync and a sale against canned answers), SQLite (the
/// sample with its sales), the domain's report, the protected token store, Windows shortcuts (COM) and every window of the app with its bindings. It runs in a fresh temporary data
/// folder (Program sets it), never touches the user's data, writes a report and ends with exit code 0 (all passed) or 1. CI runs it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        // the checks read German texts and the German sample, also on an English runner of CI
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        // the sample and the canned sign-in keep their tokens in memory; only the check "token store" uses the store of the system (DPAPI, Keychain)
        TokenStore.UseMemoryForTests(true);
        var report = new StringBuilder($"TapSale {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, DeviceName = "Kasse 1" });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { Theme: ThemeChoice.Dark, DeviceName: "Kasse 1" }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"TapSaleSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"TapSaleSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "TapSaleSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var start = JsonSerializer.Deserialize<DeviceLinkStart>(JsonSerializer.Serialize(new DeviceLinkStart("ABCD-1234", "https://cloud.example.com/Account/Link", "poll", 600, 3), CloudContract.Json), CloudContract.Json);
            Ensure(start is { Code: "ABCD-1234", PollToken: "poll", ExpiresInSeconds: 600 }, "sign-in not read back");
            var handoff = new DeviceHandoff("https://cloud.example.com", "poll", "anna", now.AddHours(1));
            Ensure(JsonSerializer.Deserialize<DeviceHandoff>(JsonSerializer.Serialize(handoff, CloudContract.Json), CloudContract.Json) is { PollToken: "poll" }, "hand-over not read back");
            Ensure(CloudApps.Find(CloudApps.TapSale) is not null, "app id missing in the contract");
            return Task.FromResult("");
        });

        await Check("sample (SQLite, sales, shifts, report, CSV)", () =>
        {
            SyncService.RunsInBackground = false;
            var sample = SampleData.Create();
            TapSaleStore.Close();
            var report = ReportService.Build(sample.Fair);
            Ensure(report is { SaleCount: > 80, CancellationCount: 1, ByShift.Count: 5 } && report.RevenueCents > 0, $"{report.SaleCount} sales, {report.ByShift.Count} shifts");
            Ensure(report.RevenueCents == report.ByProduct.Sum(row => row.RevenueCents) && report.RevenueCents == report.ByDay.Sum(row => row.RevenueCents), "the sums of the report differ");
            Ensure(SaleService.ExportCsv(sample.Fair, new SaleFilter()).Length > 5000, "CSV too short");
            var product = ListService.SaveProduct(sample.Market, null, new ProductInput("Selbsttest", "3,50", ProductKind.Product, null, "#167D6D", "tag"));
            var cart = new Cart();
            cart.Add(product);
            var sale = SaleService.Complete(cart.Checkout(ListService.Get(sample.Market)), 500);
            Ensure(SaleService.Find(sample.Market, sale.Id)?.Sale.ChangeCents == 150, "the sale was not read back");
            return Task.FromResult($"{report.SaleCount} sales, {Money.Format(report.RevenueCents, Currencies.Of(null), "de")}");
        });

        await Check("app API (sign-in in the browser, a round of the sync, a sale)", async () =>
        {
            var host = new CannedHost();
            AppApiClient.HandlerForTests = () => host;
            ConnectionService.PollIntervalForTests = TimeSpan.FromMilliseconds(10);
            try
            {
                var pending = await ConnectionService.StartSignInAsync(ConnectionKind.Server, "selbsttest.example.com");
                Ensure(pending is { UserCode: "WXYZ-1234", ServerUrl: "https://selbsttest.example.com" }, "sign-in not started");
                var connection = await ConnectionService.CompleteSignInAsync(pending);
                Ensure(connection is { PersonName: "Selbst Test", TimeZone: "Europe/Berlin" } && connection.Can("share"), "person not read");
                await SyncService.RoundAsync(connection.Id);
                var entry = ListService.List().Single(list => list.Connection.Id == connection.Id);
                Ensure(entry is { Name: "Selbsttest-Liste", CanEdit: true } && entry.List.Products[0] is { PriceCents: 350, TaxRate: 1900, Barcode: "4012345678901", Kind: ProductKind.Product }, "list not read");
                var cart = new Cart();
                cart.Add(entry.List.Products[0]);
                SaleService.Complete(cart.Checkout(entry), 350);
                await SyncService.RoundAsync(connection.Id);
                Ensure(host.Sales == 1 && SyncService.StatusOf(ConnectionService.Get(connection.Id)).Pending == 0, "the sale was not sent");
                await ConnectionService.DisconnectAsync(connection.Id);
            }
            finally
            {
                AppApiClient.HandlerForTests = null;
                ConnectionService.PollIntervalForTests = null;
            }

            return "";
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            TokenStore.UseMemoryForTests(false);
            try
            {
                var stored = TokenStore.Save("self-test", "geheim");
                Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
                TokenStore.Delete("self-test");
            }
            finally
            {
                TokenStore.UseMemoryForTests(true);
            }

            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "TapSale.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("receipt (Skia, printers of the system)", () =>
        {
            var rows = PrintService.SampleRows(null, new ReceiptTexts("Selbsttest\nFestplatz 1", "Danke!"));
            using var sheet = new Printing.ReceiptSheet(rows, PaperWidths.Points(72));
            var slices = sheet.Slices(sheet.Height / 2);
            Ensure(slices.Count >= 2 && Math.Abs(slices.Sum(slice => slice.Height) - sheet.Height) < 0.01, "the pages are not the receipt");
            var raster = sheet.Render(slices[0], 203, 0, 400);
            Ensure(raster.Pixels.Length == raster.Width * 400 * 4 && raster.Pixels.Contains((byte)0) && raster.Pixels.Contains((byte)255), "nothing drawn");
            var file = Path.Combine(AppPaths.DataDirectory, "receipt.pdf");
            using (var stream = File.Create(file))
            {
                sheet.WritePdf(stream, slices, 250, sheet.Height, 10, 10);
            }

            Ensure(File.ReadAllBytes(file).AsSpan().StartsWith("%PDF"u8), "no PDF written");
            return Task.FromResult($"{PrintService.Printers().Count} printers");
        });

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle(20);
            Ensure(window.TillPage.Tiles.Count >= 2, $"the till shows {window.TillPage.Tiles.Count} products");
            window.TillPage.Add(window.TillPage.Tiles[0].Product);
            window.TillPage.Pay();
            await Settle();
            Ensure(window.TillPage.Payment is not null, "no payment");
            window.TillPage.Payment!.Book();
            await Settle();
            window.TillPage.ShowShift();
            await Settle();
            Ensure(window.TillPage.Shift is not null, "no shift dialog");
            window.TillPage.CloseDialog();
            window.ShowShifts();
            await Settle();
            Ensure(window.ShiftsPage.Table.ItemCount >= 1, "no shift listed");
            window.ShowShift(ListService.Current!.Key, window.ShiftsPage.Table.SelectedItem!.Shift.Id);
            await Settle();
            window.ShowSales();
            await Settle();
            Ensure(window.SalesPage.Table.ItemCount >= 1, "no sale of today listed");
            var fair = ListService.Current!.Key;
            window.ShowSale(fair, SaleService.History(fair, new SaleFilter())[0].Sale.Id);
            await Settle();
            window.ShowReport();
            await Settle();
            window.ShowLists();
            await Settle();
            Ensure(window.ListsPage.Table.ItemCount == 3, $"{window.ListsPage.Table.ItemCount} lists listed");
            foreach (var tab in new[] { Pages.ListForm.GeneralTab, Pages.ListForm.ProductsTab, Pages.ListForm.CategoriesTab, Pages.ListForm.ReceiptTab })
            {
                window.ShowListForm(fair, tab);
                await Settle();
            }

            window.ShowProductForm(fair, ListService.Current!.List.Products[0].Id);
            await Settle();
            window.ShowCategoryForm(fair, ListService.Current!.List.Categories[0].Id);
            await Settle();
            window.ShowRefused();
            await Settle();
            window.ShowConnect();
            await Settle();
            foreach (var tab in new[] { Pages.SettingsPage.GeneralTab, Pages.SettingsPage.TillTab, Pages.SettingsPage.ReceiptsTab, Pages.SettingsPage.ConnectionsTab, Pages.SettingsPage.UpdatesTab, Pages.SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                await Settle();
            }

            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.TapSaleSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        TapSaleStore.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>A TapSale that gives one list and takes every sale: enough to run the real client, the JSON and the sync in the trimmed program.</summary>
    private sealed class CannedHost : HttpMessageHandler
    {
        private const string List = """{"id":"5f0c7d0e-6d1b-4b36-9c63-0a8f3c1d2e4f","name":"Selbsttest-Liste","currency":"EUR","categoryDisplayMode":"sections","isActive":true,"role":"manager","owner":{"id":"1","name":"Anna"},"memberCount":1,"scope":"all","categories":[],"products":[{"id":"6a1d8e1f-7e2c-4c47-8d74-1b904d2e3f50","versionId":"7b2e9f20-8f3d-4d58-9e85-2ca15e3f4061","name":"Cola","priceCents":350,"taxRate":1900,"barcode":"4012345678901","kind":"product","color":"#BC3C3C","icon":"drink","sortOrder":10,"isActive":true}],"revision":3,"updatedAt":"2026-07-12T15:00:00.000Z","newer":"ignored"}""";

        public int Sales { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath["/api/apps/v1/".Length..];
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var answer = path switch
            {
                "device/start" => """{"deviceCode":"d","userCode":"WXYZ-1234","verificationUrl":"https://selbsttest.example.com/Account/Apps/Link?code=WXYZ-1234","interval":3,"expiresIn":600}""",
                "device/poll" => """{"token":"tps_x","accountName":"Selbst Test"}""",
                "me" => """{"id":"9","name":"Selbst Test","email":"test@example.com","language":"de","timeZone":"Europe/Berlin","server":"tapsale","version":"1.0.0","limits":{"salesPerBatch":100,"imageBytes":5242880},"features":["share","images","wait","currency","tax","barcode","receipt"]}""",
                "lists" => $$"""{"state":"s1","lists":[{{List}}]}""",
                "sales" => Take(body),
                _ when path.EndsWith("/feed", StringComparison.Ordinal) => """{"sales":[],"shifts":[],"next":3,"hasMore":false}""",
                _ => "{}",
            };
            return new HttpResponseMessage { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }

        private string Take(string body)
        {
            using var sales = JsonDocument.Parse(body);
            var results = sales.RootElement.GetProperty("sales").EnumerateArray().Select(sale => $$"""{"id":"{{sale.GetProperty("id").GetString()}}","state":"accepted"}""").ToList();
            Sales += results.Count;
            return $$"""{"results":[{{string.Join(',', results)}}]}""";
        }
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle(int rounds = 10)
    {
        for (var round = 0; round < rounds; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}

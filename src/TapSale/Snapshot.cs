using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Core.Printing;
using TapSale.Pages;

namespace TapSale;

/// <summary>
/// "TapSale --snapshot &lt;folder&gt;": draws the windows of TapSale into PNG files without a screen (Avalonia headless with Skia, the
/// real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the pictures of docs/images and of
/// MatLauncher's store, in MatDesktop's look. It works in a temporary data folder (Program sets it) with the sample of <see cref="SampleData"/> (MatCloud with
/// "Sommerfest 2026" in its third day, a server, this computer), with a pinned clock, version 1.0.0 on the release channel and a fixed computer name. No host,
/// tray icon, registry value or update check is touched; the pages that ask a host (the people of a list, the sign-in) are drawn with fixed answers.
/// </summary>
internal static class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en" draws the pictures in English (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Sunday, 12 July 2026, 17:24.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 7, 12, 17, 24, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\TapSale";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\TapSale";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] SettingsTabs = [SettingsPage.GeneralTab, SettingsPage.TillTab, SettingsPage.ReceiptsTab, SettingsPage.ConnectionsTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "welcome", "connect-code",
        "till", "till-order", "till-list", "till-sections", "till-drilldown", "till-payment", "till-payout", "till-change", "till-receipt", "till-shift-open", "till-shift-close", "till-fullscreen", "till-narrow",
        "shifts", "shift", "sales", "sale", "report", "lists", "list-general", "list-tse", "list-products", "list-categories", "list-receipt", "list-share", "product-form", "category-form", "refused",
        .. SettingsTabs.Select(tab => $"settings-{tab}"),
        "about", "toast",
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-windows-waiting.png", "tray-icon-macos.png", "tray-icon-macos-waiting.png",
    ];

    /// <summary>The tests look at every window as it is drawn (the English texts, the pages).</summary>
    internal static Action<string, TopLevel>? InspectForTests { get; set; }

    /// <summary>True while the pictures are drawn.</summary>
    public static bool IsDrawing { get; private set; }

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: TapSale {Argument} <folder> [{LanguageArgument} de|en]");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        // the pictures are German (docs/images) unless "--language en" asks for the English ones, whatever the language of the machine
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatLanguage.Normalize(args[at + 1]) ?? MatLanguage.German : MatLanguage.German;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        TapSaleStore.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder, IReadOnlyList<string>? themes = null)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        {
            // the setting Language is the one the pictures are drawn in (the row shows it chosen, without "Restart now")
            SettingsService.Update(settings => settings with { Language = MatLanguage.Setting });
            foreach (var theme in themes ?? Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderFirstStart(folder, theme, report);
                RenderMainWindow(folder, theme, report);
                RenderToast(folder, theme, report);
            }

            RenderTrayIcons(folder, report);
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, TapSaleSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.TapSaleSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            run.Progress.Report(new MatSetupReport(F("Installiere TapSale nach {0}", "Installing TapSale to {0}", ProgramFolder), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Programmdatei kopiert", "Program file copied"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Startmenü-Eintrag angelegt", "Start menu entry created"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Autostart bei der Windows-Anmeldung eingerichtet", "Set to start at Windows sign-in"), MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    /// <summary>A computer without any connection: the welcome, and the code of a sign-in that waits for the browser.</summary>
    private static void RenderFirstStart(string folder, string theme, SnapshotReport report)
    {
        TapSaleStore.Write(store => store.Connections().ForEach(connection => store.RemoveConnection(connection.Id)));
        var window = NewWindow();
        Settle(window, waitLonger: true);
        Save(window, folder, $"welcome-{theme}.png", report);
        window.ConnectPage.ShowCodeForSnapshot(ConnectionKind.MatCloud, "KTRM-4829");
        Settle(window);
        Save(window, folder, $"connect-code-{theme}.png", report);
        Close(window);
    }

    private static MainWindow NewWindow()
    {
        var window = new MainWindow { WindowState = WindowState.Normal };
        window.ShowFromTray();
        window.Width = 1280;
        window.Height = 840;
        return window;
    }

    private static void Close(MainWindow window)
    {
        window.IsExiting = true;
        window.Close();
    }

    private static void RenderMainWindow(string folder, string theme, SnapshotReport report)
    {
        TapSaleStore.Write(store => store.Connections().ForEach(connection => store.RemoveConnection(connection.Id)));
        var sample = SampleData.Create();
        foreach (var connection in new[] { sample.Cloud, sample.Server })
        {
            SyncService.Report(new ConnectionStatus(connection.Id, ConnectionState.Online, T("Abgeglichen", "In sync")));
        }

        SettingsService.Remember(settings => settings with { TillView = TillView.Tiles, IsSidebarCollapsed = false });
        var window = NewWindow();
        var till = window.TillPage;
        void Shot(string name, bool waitLonger = false)
        {
            Settle(window, waitLonger);
            Save(window, folder, $"{name}-{theme}.png", report);
        }

        Product Find(int index) => ListService.ProductsOf(ListService.Get(sample.Fair).List)[index];
        void Mode(CategoryDisplayMode mode)
        {
            var list = ListService.Get(sample.Fair);
            TapSaleStore.Write(store => store.SaveList(list.Connection.Id, list.List with { CategoryDisplayMode = mode }));
            till.Refresh();
        }

        void Order()
        {
            foreach (var (product, count) in new[] { (1, 3), (0, 1), (5, 2), (7, 1), (10, 4), (11, 2) })
            {
                till.Cart.SetQuantity(Find(product), count);
            }
        }

        Shot("till", waitLonger: true);
        Order();
        Shot("till-order");
        SettingsService.Remember(settings => settings with { TillView = TillView.List });
        Shot("till-list");
        SettingsService.Remember(settings => settings with { TillView = TillView.Tiles });
        Mode(CategoryDisplayMode.Sections);
        Shot("till-sections");
        Mode(CategoryDisplayMode.Drilldown);
        Shot("till-drilldown");
        Mode(CategoryDisplayMode.Filter);

        till.Pay();
        till.Payment!.Cash.Set(5000);
        Shot("till-payment");
        till.Payment.Book();
        Shot("till-change");
        // the same at a list with a security device: the receipt is there by itself
        var plain = ListService.Get(sample.Fair);
        TapSaleStore.Write(store => store.SaveList(plain.Connection.Id, plain.List with { Fiscal = SampleData.Seller, ReceiptHeader = null }));
        till.Refresh();
        till.ShowReceipt(ListService.Get(sample.Fair), SampleData.Signed(till.LastSale!));
        Shot("till-receipt");
        till.CloseDialog();
        window.ShowListForm(sample.Fair, Pages.ListForm.GeneralTab);
        window.ListForm.ScrollToFiscal();
        Shot("list-tse");
        window.ShowTill();
        TapSaleStore.Write(store => store.SaveList(plain.Connection.Id, plain.List));
        till.Refresh();
        // the sale of the picture goes again: every picture shows the same numbers
        TapSaleStore.Write(store => store.RemoveSale(sample.Cloud.Id, till.LastSale!.Id));
        TapSaleStore.Write(store => store.Outbox(sample.Cloud.Id).ForEach(call => store.RemoveOutbox(call.Sequence)));
        till.Cart.SetQuantity(Find(11), 4);
        till.Cart.SetQuantity(Find(7), 1);
        till.Pay();
        Shot("till-payout");
        till.CloseDialog();
        till.Cart.Clear();

        till.ShowShift();
        till.Shift!.Cash.Set(till.Shift.ExpectedCents - 50);
        Shot("till-shift-close");
        till.CloseDialog();
        ListService.Open(sample.Market);
        Settle(window);
        till.ShowShift();
        till.Shift!.Cash.Type("50");
        Shot("till-shift-open");
        till.CloseDialog();
        ListService.Open(sample.Fair);
        Settle(window);

        Order();
        window.ToggleFullScreen();
        window.Width = 1366;
        window.Height = 768;
        Shot("till-fullscreen", waitLonger: true);
        window.ToggleFullScreen();
        window.Width = 940;
        window.Height = 640;
        Shot("till-narrow", waitLonger: true);
        window.Width = 1280;
        window.Height = 840;
        till.Cart.Clear();

        window.ShowShifts();
        Shot("shifts", waitLonger: true);
        window.ShowShift(sample.Fair, ShiftService.List(sample.Fair).First(shift => !shift.IsOpen).Shift.Id);
        Shot("shift", waitLonger: true);
        window.ShowSales();
        window.SalesPage.Period.Choice.SelectedIndex = 2;
        Shot("sales", waitLonger: true);
        var sale = SaleService.History(sample.Fair, new SaleFilter()).First(entry => entry.IsCancelled).Sale;
        window.ShowSale(sample.Fair, sale.Id);
        Shot("sale");
        window.ShowReport();
        window.ReportPage.Period.Choice.SelectedIndex = 2;
        Shot("report", waitLonger: true);

        window.ShowLists();
        Shot("lists");
        window.ShowListForm(sample.Fair);
        Shot("list-general");
        window.ListForm.SelectTab(ListForm.ProductsTab);
        Shot("list-products");
        window.ListForm.SelectTab(ListForm.CategoriesTab);
        Shot("list-categories");
        window.ListForm.SelectTab(ListForm.ReceiptTab);
        Shot("list-receipt");
        window.ListForm.SelectTab(ListForm.ShareTab);
        Settle(window, waitLonger: true);
        window.ListForm.Members.ShowForSnapshot(
        [
            new ListMember { Id = "p-anna", Name = "Anna Berger", Email = "anna@example.com", Role = ListRole.Owner, IsYou = true },
            new ListMember { Id = "p-carla", Name = "Carla Vogt", Email = "carla@example.com", Role = ListRole.Manager },
            new ListMember { Id = "p-ben", Name = "Ben Koch", Email = "ben@example.com", Role = ListRole.Seller },
        ]);
        Shot("list-share");
        window.ShowProductForm(sample.Fair, Find(5).Id);
        Shot("product-form", waitLonger: true);
        window.GoBack();
        window.ShowCategoryForm(sample.Fair, ListService.CategoriesOf(ListService.Get(sample.Fair).List)[0].Id);
        Shot("category-form");

        var refused = SaleService.History(sample.Fair, new SaleFilter()).Where(entry => entry is { IsCancellation: false, Sale.TotalCents: > 0 }).Take(2).ToList();
        var fairName = ListService.Get(sample.Fair).Name;
        for (var index = 0; index < refused.Count; index++)
        {
            var error = index == 0 ? SaleErrors.ShiftUnknown : SaleErrors.ProductUnknown;
            TapSaleStore.Write(store => store.SaveRefused(new RefusedEntry
            {
                ConnectionId = sample.Cloud.Id, Id = SampleId(index), Kind = OutboxKind.Sale, ListId = sample.Fair.ListId, ListName = fairName, Error = error,
                Message = DomainTexts.Refusal(error, MatLanguage.Code), RefusedAt = AppClock.UtcNow, Sale = refused[index].Sale with { Id = SampleId(index) },
            }));
        }

        DataEvents.Raise(DataChange.Refused);
        window.ShowRefused();
        Shot("refused");
        RefusedService.List().ToList().ForEach(RefusedService.Remove);
        window.ShowTill();
        Settle(window);

        foreach (var tab in SettingsTabs)
        {
            window.ShowSettings(tab);
            Settle(window);

            // the data folder of a typical installation, not the temporary one of the pictures
            window.SettingsPage.DataFolderRow.Description = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/TapSale" : DataFolder;
            Shot($"settings-{tab}");
        }

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/TapSale" : DataFolder;
        Shot("about");
        Close(window);
    }

    private static Guid SampleId(int index) => new($"7c1e5a4{index}-0000-4000-8000-000000000000");

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show(T("Nicht übertragen", "Not transferred"), T("Ein Server hat etwas nicht angenommen. Es ist auf diesem Computer aufgehoben.", "A server did not take something. It is kept on this computer."), isWarning: true);
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>
    /// The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the dot of the state – all transferred green, something waits
    /// amber – and on macOS the template image.
    /// </summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            foreach (var waiting in new[] { false, true })
            {
                var name = waiting ? $"tray-icon-{platform}-waiting.png" : $"tray-icon-{platform}.png";
                using var mark = Tray.TrayIcon.Mark(template);
                File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, waiting ? MatState.Waiting : MatState.Running, template));
                report.Written.Add(name);
            }
        }
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
        InspectForTests?.Invoke(name, topLevel);
    }

    /// <summary>Pins clock, version and computer name and keeps tokens, policies and autostart in memory.</summary>
    private static IDisposable Isolate()
    {
        IsDrawing = true;
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        PrintService.System = new SamplePrinterSystem(); // no printer of this machine in a picture
        TokenStore.UseMemoryForTests(true);
        SyncService.RunsInBackground = false;
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        return new Restore(() =>
        {
            AccessPolicy.UsePolicyReaderForTests(null);
            TokenStore.UseMemoryForTests(false);
            SyncService.RunsInBackground = true;
            AutostartService.UseInMemoryEntry(null);
            PrintService.System = null;
            AppInfo.Pin(null);
            AppClock.Pin(null);
            IsDrawing = false;
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "TapSale --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}

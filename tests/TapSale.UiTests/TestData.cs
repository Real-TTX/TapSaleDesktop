using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MatCloud.Contract;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Dialogs;
using TapSale.Tests;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AvaloniaTestApplication(typeof(TapSale.UiTests.TestApp))]

namespace TapSale.UiTests;

public static class TestApp
{
    /// <summary>What late work of a test threw on the dispatcher (it never takes the next test with it).</summary>
    public static List<Exception> LateErrors { get; } = [];

    // A dispatcher whose test ended must not stay the context of the thread (the next test would wait for it for ever), and an exception of late work is
    // taken, not thrown into the next test – see the hang patterns of the Thix apps.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .AfterPlatformServicesSetup(_ => SynchronizationContext.SetSynchronizationContext(null))
        .AfterSetup(_ => Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            LateErrors.Add(e.Exception);
            e.Handled = true;
        });
}

/// <summary>A UI test's own world: a temporary data folder, the token store in memory, no policies, hosts in memory, the dialogs of the system answered by the test.</summary>
internal sealed class TestData : IDisposable
{
    private readonly List<MainWindow> _windows = [];

    public TestData()
    {
        Folder = Path.Combine(Path.GetTempPath(), "tapsale-uitests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        TestApp.LateErrors.Clear();
        TapSaleStore.Close();
        AppPaths.UseDirectoryForTests(Path.Combine(Folder, "data"));
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff");
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        AutostartService.UseInMemoryEntry(false);
        AppApiClient.HandlerForTests = () => Network;
        ConnectionService.PollIntervalForTests = TimeSpan.FromMilliseconds(10);
        SyncService.RunsInBackground = false;
        AppClock.Pin(null);
        Ui.OpenExternalForTests = Opened.Add;
        FilePicker.SaveAnswerForTests = (_, name) => SavedFile = Path.Combine(Folder, name);
        FilePicker.OpenAnswerForTests = _ => OpenedFiles;
    }

    public string Folder { get; }

    public FakeNetwork Network { get; } = new();

    public List<string> Opened { get; } = [];

    public string? SavedFile { get; private set; }

    public List<string> OpenedFiles { get; } = [];

    /// <summary>A list on this computer: Bier 3,50 (Getränke), Wurst 4,00 (Essen), Pfand 2,00 and Pfand zurück.</summary>
    public static ListKey AddFair(string name = "Sommerfest")
    {
        var key = ListService.Create(ConnectionService.AddLocal("Anna").Id, name).Key;
        Fill(key);
        ListService.Open(key);
        return key;
    }

    public static void Fill(ListKey key)
    {
        var drinks = ListService.SaveCategory(key, null, new CategoryInput("Getränke", "#4C6FD1", "drink"));
        var food = ListService.SaveCategory(key, null, new CategoryInput("Essen", "#D9682B", "food"));
        ListService.SaveProduct(key, null, new ProductInput("Bier", "3,50", ProductKind.Product, drinks.Id, "#C98A1B", "beer"));
        ListService.SaveProduct(key, null, new ProductInput("Wurst", "4,00", ProductKind.Product, food.Id, "#D9682B", "sausage"));
        ListService.SaveProduct(key, null, new ProductInput("Pfand", "2", ProductKind.DepositCharge, null, "#167D6D", "deposit"));
        ListService.SaveProduct(key, null, new ProductInput("Pfand zurück", "2", ProductKind.DepositReturn, null, "#6B7280", "deposit"));
    }

    public async Task<MainWindow> WindowAsync()
    {
        // a person types: every sign a second after the last one, whatever the speed of the machine (a test with a scanner brings its own clock)
        var typed = TimeSpan.Zero;
        var window = new MainWindow { Width = 1280, Height = 840, ScanClock = () => typed += TimeSpan.FromSeconds(1) };
        _windows.Add(window);
        window.Show();
        await SettleAsync();
        return window;
    }

    public static async Task SettleAsync(int rounds = 5)
    {
        for (var round = 0; round < rounds; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(15);
        }

        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Waits (pumping the dispatcher) until the condition holds, at most 20 seconds (a CI runner is slower).</summary>
    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            if (condition())
            {
                return;
            }

            await SettleAsync(1);
        }

        Assert.Fail($"Waited in vain: {what}");
    }

    public static async Task ClickAsync(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled, $"{Avalonia.Automation.AutomationProperties.GetName(button)} cannot be pressed");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await SettleAsync();
    }

    /// <summary>A key of the keyboard, as the window gets it.</summary>
    public static async Task PressAsync(TopLevel window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        await SettleAsync(3);
    }

    public static async Task TypeAsync(TopLevel window, string text)
    {
        foreach (var character in text)
        {
            window.KeyTextInput(character.ToString());
        }

        await SettleAsync(3);
    }

    /// <summary>Answers the question that is asked now.</summary>
    public static async Task AnswerAsync(bool confirmed)
    {
        await UntilAsync(() => ConfirmDialog.Current is not null, "a question");
        ConfirmDialog.Current!.Answer(confirmed);
        await SettleAsync();
    }

    public void Dispose()
    {
        foreach (var window in _windows)
        {
            window.IsExiting = true;
            window.Close();
        }

        Dispatcher.UIThread.RunJobs();
        Ui.OpenExternalForTests = null;
        FilePicker.SaveAnswerForTests = null;
        FilePicker.OpenAnswerForTests = null;
        SyncService.StopAll();
        SyncService.RunsInBackground = true;
        TapSaleStore.Close();
        AppApiClient.HandlerForTests = null;
        ConnectionService.PollIntervalForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        AutostartService.UseInMemoryEntry(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // a scanner holds a file: the temporary folder of the system is cleaned anyway
        }

        Assert.Empty(TestApp.LateErrors);
    }
}

/// <summary>Where the sources are, for the tests that read them: the folder of TapSale.slnx above the test run.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "TapSale.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("TapSale.slnx was not found above " + AppContext.BaseDirectory);
    }
}

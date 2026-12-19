using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using TapSale.Core.Business;
using TapSale.Core.Models;

namespace TapSale.UiTests;

/// <summary>The word mark TapSale in the title bar stays visible through everything the window goes through (theme, fold, maximise, hide and show, full screen, pages).</summary>
public sealed class TitleBarTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public async Task The_word_mark_stays_through_theme_fold_window_state_and_pages()
    {
        TestData.AddFair();
        var window = await _data.WindowAsync();
        var steps = new List<string>();
        void Check(string step)
        {
            var mark = WordMark(window);
            steps.Add($"{step}: {(mark is null ? "missing" : mark.IsEffectivelyVisible ? "visible" : "hidden")}");
        }

        Check("start");
        App.ApplyTheme(ThemeChoice.Dark);
        await TestData.SettleAsync();
        Check("dark");
        App.ApplyTheme(ThemeChoice.Light);
        await TestData.SettleAsync();
        Check("light");
        window.ToggleSidebar();
        await TestData.SettleAsync();
        window.ToggleSidebar();
        await TestData.SettleAsync();
        Check("fold and open");
        window.WindowState = WindowState.Maximized;
        await TestData.SettleAsync();
        Check("maximised");
        window.WindowState = WindowState.Normal;
        await TestData.SettleAsync();
        Check("normal");
        window.Hide();
        await TestData.SettleAsync();
        window.ShowFromTray();
        await TestData.SettleAsync();
        Check("hidden and shown");
        window.ToggleFullScreen();
        await TestData.SettleAsync();
        Assert.False(WordMark(window)?.IsEffectivelyVisible ?? false);
        window.ShowSettings();
        await TestData.SettleAsync();
        Check("out of full screen");
        App.ApplyTheme(ThemeChoice.System);
        await TestData.SettleAsync();
        Check("system");

        Assert.All(steps, step => Assert.EndsWith(": visible", step));
    }

    [AvaloniaFact]
    public async Task The_word_mark_comes_back_when_a_menu_that_started_folded_is_opened()
    {
        SettingsService.Remember(settings => settings with { IsSidebarCollapsed = true });
        var window = await _data.WindowAsync();
        // folded the title bar keeps only the logo – on macOS the name stays beside the traffic lights
        Assert.Equal(OperatingSystem.IsMacOS(), WordMark(window)!.IsEffectivelyVisible);
        window.ToggleSidebar();
        await TestData.SettleAsync();
        Assert.False(window.IsSidebarCollapsed);
        Assert.True(WordMark(window)!.IsEffectivelyVisible);
        Assert.False(SettingsService.Get().IsSidebarCollapsed);
    }

    private static TextBlock? WordMark(Window window) => window.GetVisualDescendants().OfType<TextBlock>()
        .FirstOrDefault(block => block.Inlines?.OfType<Run>().Any(run => run.Text == "Sale") == true);
}

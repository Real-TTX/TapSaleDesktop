using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using TapSale.Core.Business;
using TapSale.Core.Models;

namespace TapSale.Controls;

/// <summary>
/// The receipt of the sale that was just made. At a list with a security device (TSE) it opens by itself – whoever sells there has to hand one out (§ 146a (2) AO) – until somebody
/// says otherwise. Enter or Esc closes it, and so does the next product that is scanned.
/// </summary>
internal sealed class ReceiptDialog : OverlayDialog
{
    private readonly PaperView _paper = new();

    public ReceiptDialog(ListEntry list, Sale sale, string change)
        : base(T("Beleg", "Receipt"))
    {
        Width = 470;
        _paper.HorizontalAlignment = HorizontalAlignment.Center;
        _paper.Show(PrintService.RowsOf(list, sale));
        Print = Ui.Button("print", T("Drucken", "Print"), "MatButton.Primary");
        Print.Focusable = false;
        Print.Click += (_, _) => PrintRequested?.Invoke(this, EventArgs.Empty);
        var close = Ui.Button("check", T("Fertig", "Done"));
        close.Focusable = false;
        close.Click += (_, _) => RequestClose();
        Always = new CheckBox { Content = T("Nach jedem Verkauf zeigen", "Show after every sale"), IsChecked = SettingsService.Get().ShowsReceiptOf(list), Focusable = false };
        Always.IsCheckedChanged += (_, _) => SettingsService.Update(settings => settings with { ShowEveryReceipt = Always.IsChecked == true });
        Body = new DockPanel
        {
            Children =
            {
                Ui.Docked(new TextBlock { Text = change, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) }, Dock.Top),
                Ui.Docked(new StackPanel
                {
                    Spacing = 12,
                    Margin = new Thickness(0, 14, 0, 0),
                    Children = { Always, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Print, close } } },
                }, Dock.Bottom),
                new ScrollViewer { Content = _paper, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 620 },
            },
        };
        AutomationProperties.SetName(Print, T("Beleg drucken", "Print receipt"));
    }

    public event EventHandler? PrintRequested;

    public Button Print { get; }

    public CheckBox Always { get; }

    public override bool HandleKey(KeyEventArgs e)
    {
        if (e.Key is not Key.Enter)
        {
            return false;
        }

        RequestClose();
        return true;
    }
}

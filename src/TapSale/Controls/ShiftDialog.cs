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
/// Opens a shift with the cash that is in the drawer, or closes it: what the drawer should hold, the cash counted, the difference at once, and a name if one
/// likes. Nothing is corrected: the difference is kept as it was counted.
/// </summary>
internal sealed class ShiftDialog : OverlayDialog
{
    private readonly ListEntry _list;
    private readonly ShiftState? _shift;
    private readonly TextBlock _difference = new() { FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Border _differenceBox;

    /// <param name="list">The list of the shift.</param>
    /// <param name="shift">The open shift to close; null: open one.</param>
    public ShiftDialog(ListEntry list, ShiftState? shift)
        : base(shift is null ? T("Schicht öffnen", "Open a shift") : T("Schicht schließen", "Close the shift"))
    {
        _list = list;
        _shift = shift;
        Cash = new CashEntry(list.Currency);
        Width = shift is null ? 460 : 800;
        Keypad = new Keypad(shift is null ? T("Wechselgeld in der Kasse", "Cash in the drawer") : T("Gezähltes Geld in der Kasse", "Cash counted in the drawer"), Cash);
        _differenceBox = new Border
        {
            Padding = new Thickness(16, 10),
            Child = new DockPanel { Children = { Ui.Docked(Ui.Text(T("Differenz", "Difference")), Dock.Left), _difference } },
        }.Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
        AutomationProperties.SetName(NameBox, T("Name der Schicht", "Name of the shift"));

        Confirm = new Button
        {
            Content = new IconLabel { Icon = shift is null ? "play" : "check", IconSize = 20, Text = shift is null ? T("Schicht öffnen", "Open shift") : T("Schicht schließen", "Close shift"), HorizontalAlignment = HorizontalAlignment.Center },
            Height = 54,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FontSize = MatTokens.Type.FsLg,
            Focusable = false, // Enter and Esc are the keys of the dialog
        }.Themed("MatButton.Primary");
        Confirm.Click += (_, _) => Save();
        var back = new Button { Content = new IconLabel { Icon = "back", Text = T("Zurück", "Back") }, Height = 54, Padding = new Thickness(20, 0), Focusable = false };
        back.Click += (_, _) => RequestClose();
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto"), Children = { Confirm, Ui.Cell(back, 0, 2) } };

        if (shift is null)
        {
            Body = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = F("Zähle das Geld, mit dem du an „{0}“ beginnst. Am Ende der Schicht zeigt TapSale, was in der Kasse sein sollte.", "Count the cash you start with at “{0}”. At the end of the shift TapSale shows what the drawer should hold.", list.Name), TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"),
                    Message, Keypad, buttons,
                },
            };
        }
        else
        {
            Body = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,24,400"),
                Children = { Summary(shift), Ui.Cell(new StackPanel { Spacing = 14, Children = { Message, Keypad, _differenceBox, buttons } }, 0, 2) },
            };
        }

        Cash.Changed += (_, _) => Refresh();
        Refresh();
    }

    /// <summary>The shift was opened or closed.</summary>
    public event EventHandler<ShiftState>? Saved;

    public CashEntry Cash { get; }

    public Keypad Keypad { get; }

    public TextBox NameBox { get; } = new() { Watermark = T("z. B. Samstagabend", "e.g. Saturday evening"), MaxLength = Limits.ShiftName };

    public Button Confirm { get; }

    public InfoBar Message { get; } = new() { Margin = new Thickness(0) };

    public string DifferenceText => _difference.Text ?? "";

    /// <summary>What the drawer should hold (a shift that is closed).</summary>
    public long ExpectedCents => _shift?.Row.ExpectedCents ?? 0;

    public override bool HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Save();
            return true;
        }

        return Keypad.HandleKey(e);
    }

    public override bool HandleText(string? text) => Keypad.HandleText(text);

    public override void BeginScan() => Cash.Remember();

    public override void ForgetScan() => Cash.Restore();

    public void Save()
    {
        if (!Confirm.IsEnabled)
        {
            return;
        }

        Confirm.IsEnabled = false;
        try
        {
            var amount = Cash.Cents is { } cents ? Money.Plain(cents, _list.Currency, MatLanguage.Code) : _shift is null ? "0" : "";
            Saved?.Invoke(this, _shift is null ? ShiftService.Open(_list.Key, amount) : ShiftService.Close(_list.Connection.Id, _shift.Shift.Id, amount, NameBox.Text));
        }
        catch (BusinessException exception)
        {
            Message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            Confirm.IsEnabled = true;
        }
    }

    private void Refresh()
    {
        if (_shift is null)
        {
            return;
        }

        var difference = ShiftRules.Difference(Cash.Cents, _shift.Row.ExpectedCents);
        _difference.Text = difference is { } cents ? Formats.Signed(cents, _list.Currency) : "–";
        var tone = difference switch { null => Tone.Muted, 0 => Tone.Success, _ => Tone.Warning };
        _differenceBox.Use(Border.BackgroundProperty, Tones.Background(tone));
        _difference.Use(TextBlock.ForegroundProperty, tone == Tone.Muted ? "Mat.TextMuted" : Tones.Text(tone));
    }

    private Control Summary(ShiftState shift)
    {
        var zone = _list.Connection.Zone;
        var facts = new MatFacts
        {
            LabelWidth = 130,
            Facts =
            [
                new MatFact(T("Verkaufsliste", "Sale list"), _list.Name),
                new MatFact(T("Geöffnet", "Opened"), Formats.When(shift.Shift.OpenedAt, zone)),
                new MatFact(T("Wechselgeld", "Opening cash"), Formats.Amount(shift.Row.OpeningCents, _list.Currency)),
                new MatFact(T("Verkäufe", "Sales"), Formats.Count(shift.Row.SaleCount)),
                new MatFact(T("Einnahmen", "Revenue"), Formats.Amount(shift.Row.RevenueCents, _list.Currency)),
            ],
        };
        var expected = Ui.Text(Formats.Amount(shift.Row.ExpectedCents, _list.Currency), null, MatTokens.Type.Fs2xl, FontWeight.Bold);
        expected.HorizontalAlignment = HorizontalAlignment.Right;
        var panel = new StackPanel
        {
            Spacing = 16,
            Children =
            {
                facts,
                new DockPanel { Children = { Ui.Docked(Ui.Text(T("Soll in der Kasse", "Should be in the drawer"), "MatText.Muted"), Dock.Left), expected } },
            },
        };
        if (RefusedService.Of(_list.Key) is { Count: > 0 } refused)
        {
            var note = new InfoBar { Margin = new Thickness(0) };
            note.Show(F("{0} nicht übertragene Verkäufe ({1}) sind darin nicht enthalten.", "{0} sales that were not transferred ({1}) are not included.", refused.Count, Formats.Amount(refused.TotalCents, _list.Currency)), InfoSeverity.Warning);
            panel.Children.Add(note);
        }

        panel.Children.Add(new MatFormField { Label = T("Name (freiwillig)", "Name (optional)"), Content = NameBox, Margin = new Thickness(0) });
        return new ScrollViewer { Content = panel, VerticalAlignment = VerticalAlignment.Top, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
}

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
/// "Bezahlen": the order at the left, at the right what is to pay, the cash given (keypad, the notes of the currency, "Passend") and the change. Enter books it: with nothing
/// typed as "Passend", so two keys end a sale. When more deposit comes back than is bought it says what to pay out instead. The button is locked while the sale
/// is written, and the sale had its id before: a double tap books it once (REVIEW.md 2).
/// </summary>
internal sealed class PaymentDialog : OverlayDialog
{
    private readonly SaleDraft _draft;
    private readonly TextBlock _changeLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _change = new() { FontSize = MatTokens.Type.Fs2xl, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Border _changeBox;
    private readonly IconLabel _confirmLabel = new() { Icon = "check", IconSize = 20, HorizontalAlignment = HorizontalAlignment.Center };
    private bool _isBooking;

    /// <summary>The sale is being written, or its signature is waited for: nothing changes the amount, nothing closes the dialog.</summary>
    public bool IsBooking => _isBooking;

    /// <summary>The booking with the signature (tests).</summary>
    internal Task Booking { get; private set; } = Task.CompletedTask;

    public PaymentDialog(SaleDraft draft)
        : base(draft.IsPayout ? T("Auszahlen", "Pay out") : T("Bezahlen", "Payment"))
    {
        _draft = draft;
        Cash = new CashEntry(draft.Currency);
        Width = 820;
        Keypad = new Keypad(T("Gegeben", "Cash given"), Cash) { Placeholder = Formats.Amount(Math.Max(0, draft.TotalCents), draft.Currency) };
        _changeBox = new Border { Padding = new Thickness(16, 10), Child = new DockPanel { Children = { Ui.Docked(_changeLabel, Dock.Left), _change } } }
            .Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
        Confirm = new Button { Content = _confirmLabel, Height = 56, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, FontSize = MatTokens.Type.FsLg, Focusable = false }
            .Themed("MatButton.Primary");
        Confirm.Click += (_, _) => Book();
        var back = new Button
        {
            Content = new IconLabel { Icon = "back", Text = T("Zurück", "Back") },
            Height = 56,
            Padding = new Thickness(20, 0),
            Focusable = false,
        };
        back.Click += (_, _) => RequestClose();

        var right = new StackPanel { Spacing = 14, Children = { TotalRow(), Message } };
        if (draft.IsPayout)
        {
            right.Children.Add(new TextBlock
            {
                Text = draft.TotalCents == 0
                    ? T("Pfand und Einkauf gleichen sich aus. Es fließt kein Geld.", "Deposit and purchase balance out. No cash changes hands.")
                    : T("Es kommt mehr Pfand zurück, als gekauft wird. Zahle den Betrag aus der Kasse aus.", "More deposit comes back than is bought. Pay the amount out of the drawer."),
                TextWrapping = TextWrapping.Wrap,
            }.Themed("MatText.Muted"));
        }
        else
        {
            right.Children.Add(QuickCash());
            right.Children.Add(Keypad);
            right.Children.Add(_changeBox);
        }

        right.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,Auto"), Children = { Confirm, Ui.Cell(back, 0, 2) } });

        Body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,24,400"),
            Children = { Order(), Ui.Cell(new ScrollViewer { Content = right, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 0, 2) },
        };
        Cash.Changed += (_, _) => Refresh();
        Refresh();
    }

    /// <summary>The sale is on the disk.</summary>
    public event EventHandler<Sale>? Booked;

    public CashEntry Cash { get; }

    public Keypad Keypad { get; }

    public Button Confirm { get; }

    public InfoBar Message { get; } = new() { Margin = new Thickness(0) };

    public string ChangeText => _change.Text ?? "";

    /// <summary>The button of a note ("20 €") or "Passend" (tests).</summary>
    public Dictionary<string, Button> Quick { get; } = [];

    public override bool HandleKey(KeyEventArgs e)
    {
        if (e.Key is Key.Enter)
        {
            Book();
            return true;
        }

        return _isBooking || (!_draft.IsPayout && Keypad.HandleKey(e));
    }

    public override bool HandleText(string? text) => _isBooking || (!_draft.IsPayout && Keypad.HandleText(text));

    public override void BeginScan() => Cash.Remember();

    public override void ForgetScan() => Cash.Restore();

    /// <summary>
    /// Writes the sale and says so; a refusal of the business layer is shown and the dialog stays. At a list with a security device the change stands here until the signature is there,
    /// or the till goes on without it.
    /// </summary>
    public void Book()
    {
        if (_isBooking || !Confirm.IsEnabled)
        {
            return;
        }

        _isBooking = true;
        Confirm.IsEnabled = false;
        try
        {
            var sale = SaleService.Complete(_draft, _draft.IsPayout ? null : Cash.Cents ?? _draft.TotalCents);
            if (FiscalTill.IsWaiting(sale))
            {
                _confirmLabel.Text = T("Wird signiert …", "Signing …");
                Keypad.IsEnabled = false;
                Quick.Values.ToList().ForEach(button => button.IsEnabled = false);
                Booking = SignAsync(sale);
            }
            else
            {
                Booked?.Invoke(this, sale);
            }
        }
        catch (BusinessException exception)
        {
            Message.Show(exception.Message, InfoSeverity.Error);
            _isBooking = false;
            Refresh();
        }
        catch (Exception exception) when (exception is IOException or System.Data.Common.DbException or UnauthorizedAccessException)
        {
            Core.Infrastructure.Log.Error("The sale could not be written", exception);
            Message.Show(F("Der Verkauf konnte nicht gespeichert werden: {0} Er ist noch nicht gebucht – versuche es noch einmal.", "The sale could not be saved: {0} It is not booked yet – try again.", exception.Message), InfoSeverity.Error);
            _isBooking = false;
            Refresh();
        }
    }

    private async Task SignAsync(Sale sale)
    {
        try
        {
            sale = await FiscalTill.SignedAsync(_draft.List, sale);
        }
        catch (Exception exception) when (exception is IOException or System.Data.Common.DbException)
        {
            // the sale is on the disk since before: it only has no signature here yet
            Core.Infrastructure.Log.Error("The signature could not be kept", exception);
        }

        Booked?.Invoke(this, sale);
    }

    private void Refresh()
    {
        if (_isBooking && Booking != Task.CompletedTask)
        {
            return;
        }

        if (_draft.IsPayout)
        {
            _confirmLabel.Text = _draft.TotalCents == 0 ? T("Abschließen", "Complete") : T("Ausgezahlt", "Paid out");
            return;
        }

        var given = Cash.Cents;
        var change = (given ?? _draft.TotalCents) - _draft.TotalCents;
        var isEnough = change >= 0;
        _changeLabel.Text = isEnough ? T("Rückgeld", "Change") : T("Es fehlen", "Still missing");
        _change.Text = Formats.Amount(Math.Abs(change), _draft.Currency);
        var tone = !isEnough ? Tone.Danger : change > 0 ? Tone.Success : Tone.Muted;
        _changeBox.Use(Border.BackgroundProperty, Tones.Background(tone));
        _change.Use(TextBlock.ForegroundProperty, tone == Tone.Muted ? "Mat.Text" : Tones.Text(tone));
        _changeLabel.Use(TextBlock.ForegroundProperty, tone == Tone.Muted ? "Mat.TextMuted" : Tones.Text(tone));
        Confirm.IsEnabled = isEnough && !_isBooking;
        _confirmLabel.Text = given is null ? T("Passend abschließen", "Complete with exact cash") : T("Abschließen", "Complete");
        ToolTip.SetTip(Confirm, $"{_confirmLabel.Text} ({T("Eingabe", "Enter")})");
        AutomationProperties.SetName(Confirm, _confirmLabel.Text);
    }

    private Control TotalRow()
    {
        var amount = Ui.Text(Formats.Amount(Math.Abs(_draft.TotalCents), _draft.Currency), null, MatTokens.Type.Fs3xl, FontWeight.Bold);
        amount.HorizontalAlignment = HorizontalAlignment.Right;
        return new DockPanel
        {
            Children = { Ui.Docked(Ui.Text(_draft.IsPayout ? T("Auszuzahlen", "To pay out") : T("Zu zahlen", "To pay"), "MatText.Muted", MatTokens.Type.FsLg), Dock.Left), amount },
        };
    }

    private Control QuickCash()
    {
        var currency = _draft.Currency;
        var grid = new TileGrid { FixedColumns = currency.Notes.Count + 1, Spacing = 8 };
        void Add(string text, Action press, double size, string? shown = null)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = shown ?? text, FontWeight = FontWeight.SemiBold, FontSize = size, HorizontalAlignment = HorizontalAlignment.Center },
                Height = 46,
                Padding = new Thickness(shown is null ? 4 : 1, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Focusable = false,
            };
            AutomationProperties.SetName(button, text);
            button.Click += (_, _) => press();
            Quick[text] = button;
            grid.Children.Add(button);
        }

        Add(T("Passend", "Exact"), () => Cash.Set(_draft.TotalCents), MatTokens.Type.FsMd);
        // five stand in a row: "100 CHF" does not fit there with the font of macOS, the sign is above in the total
        var isShort = currency.Notes.Any(note => Money.FormatWhole(note, currency, MatLanguage.Code).Length > 6);
        foreach (var note in currency.Notes)
        {
            Add(Money.FormatWhole(note, currency, MatLanguage.Code), () => Cash.Set(note * currency.Unit), isShort ? MatTokens.Type.FsSm : MatTokens.Type.FsLg, isShort ? Formats.Count(note) : null);
        }

        return grid;
    }

    private Control Order()
    {
        var lines = new StackPanel();
        foreach (var line in _draft.Lines)
        {
            if (lines.Children.Count > 0)
            {
                lines.Children.Add(Ui.Line(new Thickness(0, 8)));
            }

            var total = Ui.Text(Formats.Amount(line.TotalCents, _draft.Currency), null, null, FontWeight.SemiBold);
            total.Margin = new Thickness(12, 0, 0, 0);
            lines.Children.Add(new DockPanel
            {
                Children = { Ui.Docked(total, Dock.Right), new TextBlock { Text = $"{line.Quantity} × {line.Product.Name}", TextWrapping = TextWrapping.Wrap } },
            });
        }

        return new Border
        {
            Padding = new Thickness(16),
            MaxHeight = 650,
            Child = new DockPanel
            {
                Children =
                {
                    Ui.Docked(new TextBlock { Text = T("Bestellung", "Order"), Margin = new Thickness(0, 0, 0, 12) }.Themed("MatText.SectionTitle"), Dock.Top),
                    new ScrollViewer { Content = lines, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
                },
            },
        }.Use(Border.BackgroundProperty, "Mat.Surface2").Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Dialogs;

namespace TapSale.Pages;

/// <summary>
/// "Verkäufe": what was sold at the open list, newest first, by days, seller, product and text; the CSV export of what the filter shows. Cancelling is for the
/// owner and the managers; a seller sees their own sales.
/// </summary>
internal sealed class SalesPage : UserControl
{
    private readonly PageFrame _frame = new(T("Verkäufe", "Sales"));
    private readonly EntryList<SaleEntry> _list;
    private readonly PeriodPicker _period = new();
    private readonly ComboBox _seller;
    private readonly ComboBox _product;
    private readonly ComboBox _shift;
    private readonly Button _open = Ui.Button("eye", T("Ansehen", "View"), "MatButton.Primary");
    private readonly Button _print = Ui.Button("print", T("Beleg drucken", "Print receipt"));
    private readonly Button _copy = Ui.Button("copy", T("Beleg kopieren", "Copy receipt"));
    private readonly Button _cancel = Ui.Button("undo", T("Stornieren", "Cancel sale"), "MatButton.Danger");
    private readonly Button _export = Ui.Button("download", T("CSV exportieren", "Export CSV"));
    private readonly TextBlock _sum = new() { VerticalAlignment = VerticalAlignment.Center };
    private List<PersonName> _sellers = [];
    private List<Product> _products = [];
    private List<Shift> _shifts = [];
    private Guid? _shiftAsked;
    private ListEntry? _entry;
    private bool _isLoading;
    private bool _refreshPosted;

    public SalesPage()
    {
        _list = new EntryList<SaleEntry>(T("Suchen: Produkt, Person, Beleg", "Search: product, person, receipt"), T("Verkäufe", "Sales"), Load, (_, _) => true, entry => entry.Sale.Id);
        _list.Toolbar.AddItem(_period);
        _seller = _list.Toolbar.AddChoice(T("Verkäufer", "Seller"), [T("Alle Verkäufer", "All sellers")], 155);
        _product = _list.Toolbar.AddChoice(T("Produkt", "Product"), [T("Alle Produkte", "All products")], 155);
        _shift = _list.Toolbar.AddChoice(T("Schicht", "Shift"), [T("Alle Schichten", "All shifts")], 155);
        _period.Changed += (_, _) => RefreshList();
        _period.Today = () => _entry is { } entry ? ReportService.Today(entry.Key) : AppClock.Today;
        _list.Table
            .AddColumn(T("Zeit", "Time"), "160", entry => DataTable<SaleEntry>.TextCell(Formats.When(entry.Sale.SoldAt, _entry?.Connection.Zone)))
            .AddColumn(T("Beleg", "Receipt"), "110", entry => DataTable<SaleEntry>.TextCell(SaleService.NumberOf(entry.Sale.Id), "Mat.TextMuted"))
            .AddColumn(T("Verkauft", "Sold"), "3*", entry => DataTable<SaleEntry>.TextCell(LinesOf(entry.Sale)))
            .AddColumn(T("Verkäufer", "Seller"), "1.3*", entry => DataTable<SaleEntry>.TextCell(entry.Sale.Seller.Name, "Mat.TextMuted"))
            .AddColumn(T("Schicht", "Shift"), "1.1*", entry => DataTable<SaleEntry>.TextCell(ShiftOf(entry.Sale), "Mat.TextMuted"))
            .AddColumn(T("Zustand", "State"), "130", StateOf)
            .AddColumn(T("Betrag", "Amount"), "110", entry => DataTable<SaleEntry>.TextCell(Formats.Amount(entry.Sale.TotalCents, Currencies.Of(_entry?.List.Currency)), entry.Sale.TotalCents < 0 ? "Mat.DangerText" : null, isStrong: true), alignRight: true);
        _list.Table.EmptyText = T("Keine Verkäufe in dieser Auswahl.", "No sales in this selection.");
        _list.Table.ItemActivated += (_, entry) => Open(entry);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _open.Click += (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry)
            {
                Open(entry);
            }
        };
        _copy.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry && _entry is { } list)
            {
                await Ui.CopyTextAsync(this, SaleService.ReceiptText(list.Key, entry.Sale));
                _frame.Message.Show(T("Der Beleg ist in der Zwischenablage.", "The receipt is on the clipboard."), InfoSeverity.Success);
            }
        };
        _cancel.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry && _entry is { } list)
            {
                await CancelAsync(this, _frame.Message, list, entry.Sale);
            }
        };
        _export.Click += async (_, _) => await ExportAsync();
        ActionBar.SetSeparated(_cancel, true);
        _sum.Themed("MatText.Muted");
        _sum.Margin = new Thickness(0, 0, 16, 0);
        _frame.AddHeaderButton(_export);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _print.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } entry && _entry is { } list)
            {
                await PrintAsync(_frame.Message, list.Key, entry.Sale);
            }
        };
        _frame.SetFooter(new ActionBar { Children = { _open, _print, _copy, _cancel } }, new StackPanel { Orientation = Orientation.Horizontal, Children = { _sum, _list.Pager } });
        Content = _frame;
        Ui.WhileShown(this, () => DataEvents.Changed += OnDataChanged, () => DataEvents.Changed -= OnDataChanged, Refresh);
    }

    internal DataTable<SaleEntry> Table => _list.Table;

    internal PeriodPicker Period => _period;

    internal ComboBox SellerBox => _seller;

    internal ComboBox ProductBox => _product;

    internal ComboBox ShiftBox => _shift;

    internal ListToolbar Toolbar => _list.Toolbar;

    internal Button CancelButton => _cancel;

    internal Button ExportButton => _export;

    internal Button CopyButton => _copy;

    internal Button PrintButton => _print;

    internal InfoBar Message => _frame.Message;

    /// <summary>Prints a receipt and says where it comes out, or why it does not.</summary>
    internal static async Task PrintAsync(InfoBar message, ListKey key, Sale sale)
    {
        var printer = "";
        if (await PageActions.RunAsync(message, async () => printer = await PrintService.PrintAsync(key, sale)))
        {
            message.Show(F("Der Beleg ist beim Drucker „{0}“.", "The receipt is at the printer “{0}”.", printer), InfoSeverity.Success);
        }
    }

    internal string SumText => _sum.Text ?? "";

    /// <summary>"2 × Bier, 1 × Wurst".</summary>
    internal static string LinesOf(Sale sale) => string.Join(", ", sale.Lines.Select(line => $"{line.Quantity} × {line.Name}"));

    internal static Control StateOf(SaleEntry entry) => entry switch
    {
        { IsCancellation: true } => new StatePill(T("Storno", "Cancellation"), "undo", Tone.Danger),
        { IsCancelled: true } => new StatePill(T("Storniert", "Cancelled"), "x", Tone.Muted),
        { IsPending: true } => new StatePill(T("Wartet", "Waiting"), "clock", Tone.Warning),
        _ => new StatePill(T("Gebucht", "Booked"), "check", Tone.Success),
    };

    /// <summary>Asks and cancels a sale (also for the page of a sale).</summary>
    internal static async Task<bool> CancelAsync(Control owner, InfoBar message, ListEntry list, Sale sale)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), F("Beleg {0} stornieren?", "Cancel receipt {0}?", SaleService.NumberOf(sale.Id)),
                F("{0} für {1}. Das Storno ist ein eigener Verkauf mit umgekehrten Beträgen; der Verkauf selbst bleibt stehen. Gib das Geld aus der Kasse zurück.",
                    "{0} for {1}. The cancellation is a sale of its own with the opposite amounts; the sale itself stays. Give the cash back from the drawer.", LinesOf(sale), Formats.Amount(sale.TotalCents, list.Currency)),
                T("Stornieren", "Cancel sale"), isDestructive: true))
        {
            return false;
        }

        return await PageActions.RunAsync(message, () =>
        {
            SaleService.Cancel(list.Key, sale.Id);
            return Task.CompletedTask;
        }, F("Beleg {0} ist storniert.", "Receipt {0} is cancelled.", SaleService.NumberOf(sale.Id)));
    }

    public void Refresh()
    {
        _entry = ListService.Current;
        _frame.ShowTools(_entry is not null);
        _frame.Subtitle = _entry is null ? T("Noch keine Verkaufsliste.", "No sale list yet.")
            : _entry.CanEdit ? F("An „{0}“.", "At “{0}”.", _entry.Name) : F("Deine Verkäufe an „{0}“.", "Your sales at “{0}”.", _entry.Name);
        if (_entry is { } entry)
        {
            _isLoading = true;
            _sellers = [.. SaleService.Sellers(entry.Key)];
            _products = [.. ListService.ProductsOf(entry.List, withArchived: true)];
            Fill(_seller, T("Alle Verkäufer", "All sellers"), _sellers.Select(person => person.Name));
            Fill(_product, T("Alle Produkte", "All products"), _products.Select(product => product.Name));
            _seller.IsVisible = entry.CanEdit && _sellers.Count > 1;
            FillShifts(entry);
            _isLoading = false;
        }

        RefreshList();
    }

    private void RefreshList()
    {
        if (_isLoading)
        {
            return;
        }

        _list.Refresh();
        var revenue = _list.Matching.Sum(entry => entry.Sale.TotalCents);
        var sales = _list.Matching.Count(entry => !entry.IsCancellation);
        _sum.Text = $"{(sales == 1 ? T("1 Verkauf", "1 sale") : F("{0} Verkäufe", "{0} sales", Formats.Count(sales)))} · {Formats.Amount(revenue, Currencies.Of(_entry?.List.Currency))}";
        UpdateActions();
    }

    /// <summary>Every sale of one shift, whenever it was.</summary>
    public void ChooseShift(Guid shiftId)
    {
        _shiftAsked = shiftId;
        _isLoading = true;
        _period.Choice.SelectedIndex = 4; // all days
        _seller.SelectedIndex = _product.SelectedIndex = 0;
        _list.Toolbar.SearchBox.Text = "";
        _isLoading = false;
        Refresh();
    }

    /// <summary>The filter as the business layer takes it.</summary>
    internal SaleFilter Filter()
    {
        var (from, to) = _period.Days;
        return new SaleFilter(from, to, _seller is { IsVisible: true, SelectedIndex: > 0 } ? _sellers[_seller.SelectedIndex - 1].Id : null,
            _product.SelectedIndex > 0 ? _products[_product.SelectedIndex - 1].Id : null, _list.Toolbar.SearchText,
            _shift.SelectedIndex > 0 ? _shifts[_shift.SelectedIndex - 1].Id : null);
    }

    /// <summary>The shifts of the list as a choice, the newest first; the chosen one stays (two may be called the same, so it goes by the id).</summary>
    private void FillShifts(ListEntry entry)
    {
        var chosen = _shiftAsked ?? (_shift.SelectedIndex > 0 ? _shifts[_shift.SelectedIndex - 1].Id : null);
        _shiftAsked = null;
        _shifts = [.. ShiftService.List(entry.Key).Select(state => state.Shift)];
        _shift.ItemsSource = new List<string>([T("Alle Schichten", "All shifts"), .. _shifts.Select(shift => $"{ShiftService.NameOf(shift.Name)} · {Formats.When(shift.OpenedAt, entry.Connection.Zone)}")]);
        _shift.SelectedIndex = _shifts.FindIndex(shift => shift.Id == chosen) + 1;
        _shift.IsVisible = _shifts.Count > 0;
    }

    private string ShiftOf(Sale sale) => sale.ShiftId is not { } id || _shifts.Find(shift => shift.Id == id) is not { } shift ? "–"
        : shift.Name is { Length: > 0 } name ? name
        : shift.ClosedAt is null ? T("Läuft", "Open") : T("Ohne Namen", "Unnamed");

    private IReadOnlyList<SaleEntry> Load()
    {
        if (_entry is not { } entry || _isLoading)
        {
            return [];
        }

        return SaleService.History(entry.Key, Filter());
    }

    private void Open(SaleEntry entry)
    {
        if (_entry is { } list)
        {
            Ui.MainOf(this)?.ShowSale(list.Key, entry.Sale.Id);
        }
    }

    private async Task ExportAsync()
    {
        if (_entry is not { } entry)
        {
            return;
        }

        var name = $"TapSale {CleanFileName(entry.Name)} {ReportService.Today(entry.Key):yyyy-MM-dd}.csv";
        if (await FilePicker.SaveAsync(this, T("Verkäufe exportieren", "Export sales"), name, T("CSV-Tabelle", "CSV table"), ".csv") is { } file)
        {
            await PageActions.RunAsync(_frame.Message, () => File.WriteAllBytesAsync(file, SaleService.ExportCsv(entry.Key, Filter())),
                F("Gespeichert: {0}", "Saved: {0}", Path.GetFileName(file)));
        }
    }

    internal static string CleanFileName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is ':' or '/' ? '-' : c));

    private void UpdateActions()
    {
        var entry = _list.Table.SelectedItem;
        _open.IsEnabled = _print.IsEnabled = _copy.IsEnabled = entry is not null;
        _cancel.IsVisible = _entry?.CanCancel == true;
        _cancel.IsEnabled = entry is { IsCancellation: false, IsCancelled: false };
        _export.IsEnabled = _list.Matching.Count > 0;
    }

    /// <summary>The entries of a choice again, with the chosen one kept.</summary>
    private static void Fill(ComboBox box, string all, IEnumerable<string> names)
    {
        var chosen = box.SelectedIndex > 0 ? box.SelectedItem as string : null;
        var entries = new List<string> { all };
        entries.AddRange(names);
        box.ItemsSource = entries;
        box.SelectedIndex = chosen is not null && entries.IndexOf(chosen) is > 0 and var index ? index : 0;
    }

    private void OnDataChanged(object? sender, DataChange change)
    {
        if (_refreshPosted || change == DataChange.Refused)
        {
            return;
        }

        _refreshPosted = true;
        Ui.Post(() =>
        {
            _refreshPosted = false;
            Refresh();
        });
    }
}

/// <summary>One sale: when, who, at which till, its lines, the cash, and the cancellation with a way to it.</summary>
internal sealed class SalePage : UserControl
{
    private readonly PageFrame _frame = new(T("Beleg", "Receipt"));
    private readonly StackPanel _body = new() { Spacing = 18, Width = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _print = Ui.Button("print", T("Beleg drucken", "Print receipt"), "MatButton.Primary");
    private readonly Button _copy = Ui.Button("copy", T("Beleg kopieren", "Copy receipt"));
    private readonly Button _other = Ui.Button("link", "");
    private readonly Button _cancel = Ui.Button("undo", T("Stornieren", "Cancel sale"), "MatButton.Danger");
    private ListKey _key;
    private Guid _id;

    public SalePage()
    {
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _copy.Click += async (_, _) =>
        {
            if (SaleService.Find(_key, _id) is { } entry)
            {
                await Ui.CopyTextAsync(this, SaleService.ReceiptText(_key, entry.Sale));
                _frame.Message.Show(T("Der Beleg ist in der Zwischenablage.", "The receipt is on the clipboard."), InfoSeverity.Success);
            }
        };
        _print.Click += async (_, _) =>
        {
            if (SaleService.Find(_key, _id) is { } entry)
            {
                await SalesPage.PrintAsync(_frame.Message, _key, entry.Sale);
            }
        };
        _other.Click += (_, _) =>
        {
            if (SaleService.Find(_key, _id) is { } entry && (entry.CancelledBy?.Id ?? entry.Sale.OriginalId) is { } other)
            {
                Load(_key, other);
            }
        };
        _cancel.Click += async (_, _) =>
        {
            if (SaleService.Find(_key, _id) is { } entry && await SalesPage.CancelAsync(this, _frame.Message, ListService.Get(_key), entry.Sale))
            {
                Show();
            }
        };
        ActionBar.SetSeparated(_cancel, true);
        _frame.Body = PageFrame.FormBody(_body, 760);
        _frame.SetFooter(new ActionBar { Children = { _print, _back, _copy, _other, _cancel } });
        Content = _frame;
    }

    internal Button CancelButton => _cancel;

    internal Button CopyButton => _copy;

    internal Button PrintButton => _print;

    internal Button OtherButton => _other;

    internal InfoBar Message => _frame.Message;

    public void Load(ListKey key, Guid saleId)
    {
        _key = key;
        _id = saleId;
        _frame.Message.Hide();
        Show();
    }

    private void Show()
    {
        _body.Children.Clear();
        if (ListService.Find(_key) is not { } list || SaleService.Find(_key, _id) is not { } entry)
        {
            _frame.Message.Show(T("Diesen Verkauf gibt es hier nicht mehr.", "This sale is no longer here."), InfoSeverity.Warning);
            _copy.IsEnabled = _print.IsEnabled = false;
            _other.IsVisible = _cancel.IsVisible = false;
            return;
        }

        var sale = entry.Sale;
        _copy.IsEnabled = _print.IsEnabled = true;
        _frame.TitleText.Text = entry.IsCancellation ? F("Storno {0}", "Cancellation {0}", SaleService.NumberOf(sale.Id)) : F("Beleg {0}", "Receipt {0}", SaleService.NumberOf(sale.Id));
        _frame.Subtitle = F("An „{0}“", "At “{0}”", list.Name);
        var shift = sale.ShiftId is { } shiftId ? ShiftService.Find(_key.ConnectionId, shiftId) : null;
        _body.Children.Add(SalesPage.StateOf(entry));
        _body.Children.Add(new MatFacts
        {
            Facts =
            [
                new MatFact(T("Verkauft", "Sold"), Formats.When(sale.SoldAt, list.Connection.Zone)),
                new MatFact(T("Verkäufer", "Seller"), sale.Seller.Name),
                new MatFact(T("Kasse", "Till"), sale.Device.Length > 0 ? sale.Device : "–"),
                new MatFact(T("Schicht", "Shift"), shift is null ? "–" : shift.Shift.Name is { Length: > 0 } name ? name : F("seit {0}", "since {0}", Formats.When(shift.Shift.OpenedAt, list.Connection.Zone))),
            ],
        });

        var rows = new StackPanel();
        foreach (var line in sale.Lines)
        {
            var amount = Ui.Text(Formats.Amount(line.TotalCents, list.Currency), null, null, Avalonia.Media.FontWeight.SemiBold);
            var price = Ui.Text(Formats.Amount(line.PriceCents, list.Currency), "MatText.Muted");
            price.Margin = new Thickness(0, 0, 26, 0);
            rows.Children.Add(new DockPanel { Margin = new Thickness(0, 7), Children = { Ui.Docked(amount, Dock.Right), Ui.Docked(price, Dock.Right), Ui.Text($"{line.Quantity} × {line.Name}") } });
            rows.Children.Add(Ui.Line(default));
        }

        void Sum(string label, long cents, bool isStrong)
        {
            var amount = Ui.Text(Formats.Amount(cents, list.Currency), null, isStrong ? MatTokens.Type.FsXl : null, isStrong ? Avalonia.Media.FontWeight.Bold : null);
            rows.Children.Add(new DockPanel { Margin = new Thickness(0, isStrong ? 12 : 4, 0, 0), Children = { Ui.Docked(amount, Dock.Right), Ui.Text(label, isStrong ? null : "MatText.Muted", isStrong ? MatTokens.Type.FsLg : null, isStrong ? Avalonia.Media.FontWeight.SemiBold : null) } });
        }

        Sum(T("Summe", "Total"), sale.TotalCents, isStrong: true);
        if (sale.TenderedCents is { } tendered)
        {
            Sum(T("Gegeben", "Cash given"), tendered, isStrong: false);
            Sum(T("Rückgeld", "Change"), sale.ChangeCents ?? 0, isStrong: false);
        }

        foreach (var tax in TaxRates.Sums(sale.Lines.Select(line => (line.TaxRate, line.TotalCents))))
        {
            if (tax.TaxRate is { } rate)
            {
                Sum(F("Darin {0} MwSt.", "Including {0} VAT", TaxRates.Format(rate, MatLanguage.Code)), tax.TaxCents, isStrong: false);
            }
        }

        _body.Children.Add(Ui.Card(rows));
        _other.IsVisible = entry.CancelledBy is not null || sale.OriginalId is not null;
        _other.Content = new IconLabel { Icon = "link", Text = entry.IsCancellation ? T("Zum Verkauf", "To the sale") : T("Zum Storno", "To the cancellation") };
        AutomationProperties.SetName(_other, entry.IsCancellation ? T("Zum Verkauf", "To the sale") : T("Zum Storno", "To the cancellation"));
        _cancel.IsVisible = list.CanCancel && !entry.IsCancellation && !entry.IsCancelled;
    }
}

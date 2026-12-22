using Avalonia;
using Avalonia.Controls;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Dialogs;

namespace TapSale.Pages;

/// <summary>
/// "Kassenschicht": the open shift of the person at the open list with what its drawer should hold, and every shift before it with the cash counted and the
/// difference. Opening and closing happen at the till (<see cref="TillPage.ShowShift"/>), where one goes on selling.
/// </summary>
internal sealed class ShiftsPage : UserControl
{
    private readonly PageFrame _frame = new(T("Kassenschicht", "Cash shift"));
    private readonly EntryList<ShiftState> _list;
    private readonly StatTile _since = new("clock", T("Offen seit", "Open since"), isCompact: true);
    private readonly StatTile _opening = new("calculator", T("Wechselgeld", "Opening cash"), Tone.Muted, isCompact: true);
    private readonly StatTile _revenue = new("currency", T("Einnahmen", "Revenue"), isCompact: true);
    private readonly StatTile _expected = new("check", T("Soll in der Kasse", "Should be in the drawer"), Tone.Success, isCompact: true);
    private readonly TileGrid _tiles;
    private readonly Button _toggle = Ui.Button("play", "", "MatButton.Primary");
    private readonly Button _view = Ui.Button("chart-bar", T("Auswertung", "Report"), "MatButton.Primary");
    private readonly Button _sales = Ui.Button("list", T("Verkäufe", "Sales"));
    private readonly Button _export = Ui.Button("download", T("CSV exportieren", "Export CSV"));
    private ListEntry? _entry;
    private bool _refreshPosted;

    public ShiftsPage()
    {
        _tiles = new TileGrid { FixedColumns = 4, Margin = new Thickness(0, 0, 0, 16), Children = { _since, _opening, _revenue, _expected } };
        _list = new EntryList<ShiftState>(T("Suchen: Name, Person", "Search: name, person"), T("Schichten", "Shifts"), () => _entry is { } entry ? ShiftService.List(entry.Key) : [],
            (shift, search) => EntryList<ShiftState>.Has(ShiftService.NameOf(shift.Shift.Name), search) || EntryList<ShiftState>.Has(shift.Shift.Seller.Name, search), shift => shift.Shift.Id);
        _list.Table
            .AddColumn(T("Schicht", "Shift"), "1.5*", shift => DataTable<ShiftState>.TextCell(ShiftService.NameOf(shift.Shift.Name)))
            .AddColumn(T("Person", "Person"), "1.1*", shift => DataTable<ShiftState>.TextCell(shift.Shift.Seller.Name, "Mat.TextMuted"))
            .AddColumn(T("Beginn", "Opened"), "140", shift => DataTable<ShiftState>.TextCell(Formats.When(shift.Shift.OpenedAt, _entry?.Connection.Zone)))
            .AddColumn(T("Ende", "Closed"), "140", shift => shift.Shift.ClosedAt is { } closed
                ? DataTable<ShiftState>.TextCell(Formats.When(closed, _entry?.Connection.Zone))
                : new StatePill(T("Läuft", "Open"), "clock", Tone.Success))
            .AddColumn(T("Einnahmen", "Revenue"), "100", shift => DataTable<ShiftState>.TextCell(Amount(shift.Row.RevenueCents)), alignRight: true)
            .AddColumn(T("Soll", "Expected"), "100", shift => DataTable<ShiftState>.TextCell(Amount(shift.Row.ExpectedCents)), alignRight: true)
            .AddColumn(T("Gezählt", "Counted"), "100", shift => DataTable<ShiftState>.TextCell(shift.Row.CountedCents is { } counted ? Amount(counted) : "–"), alignRight: true)
            .AddColumn(T("Differenz", "Difference"), "100", shift => DataTable<ShiftState>.TextCell(shift.Row.DifferenceCents is { } difference ? Formats.Signed(difference, Currency) : "–",
                shift.Row.DifferenceCents is null or 0 ? null : "Mat.WarningText", isStrong: true), alignRight: true);
        _list.Table.EmptyText = T("Noch keine Schicht.", "No shift yet.");
        _list.Table.ItemActivated += (_, shift) => View(shift);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _toggle.Click += (_, _) =>
        {
            if (Ui.MainOf(this) is { } window)
            {
                window.ShowTill();
                window.TillPage.ShowShift();
            }
        };
        _view.Click += (_, _) => WithChosen(View);
        _sales.Click += (_, _) => WithChosen(shift => Ui.MainOf(this)?.ShowSalesOf(_entry!.Key, shift.Shift.Id));
        _export.Click += async (_, _) =>
        {
            if (_list.Table.SelectedItem is { } shift && _entry is { } entry)
            {
                await ExportAsync(this, _frame.Message, entry, shift);
            }
        };
        _frame.AddHeaderButton(_toggle);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = new DockPanel { Children = { Ui.Docked(_tiles, Dock.Top), _list.Table } };
        _frame.SetFooter(new ActionBar { Children = { _view, _sales, _export } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => DataEvents.Changed += OnDataChanged, () => DataEvents.Changed -= OnDataChanged, Refresh);
    }

    internal DataTable<ShiftState> Table => _list.Table;

    internal Button ToggleButton => _toggle;

    internal Button ViewButton => _view;

    internal Button SalesButton => _sales;

    internal Button ExportButton => _export;

    /// <summary>What the drawer of the open shift should hold; null: none is open.</summary>
    internal string? ExpectedText => _tiles.IsVisible ? _expected.Value : null;

    private Currency Currency => Currencies.Of(_entry?.List.Currency);

    public void Refresh()
    {
        _entry = ListService.Current;
        _frame.ShowTools(_entry is not null);
        var open = _entry is { } entry ? ShiftService.Current(entry.Key) : null;
        _frame.Subtitle = _entry is null ? T("Noch keine Verkaufsliste.", "No sale list yet.")
            : open is null ? F("An „{0}“ ist keine Schicht von dir offen. Du kannst auch ohne verkaufen.", "You have no open shift at “{0}”. You can sell without one, too.", _entry.Name)
            : F("Deine Schicht an „{0}“ läuft.", "Your shift at “{0}” is open.", _entry.Name);
        _toggle.Content = new IconLabel { Icon = open is null ? "play" : "check", Text = open is null ? T("Schicht öffnen", "Open shift") : T("Schicht schließen", "Close shift") };
        _toggle.IsEnabled = open is not null || _entry?.List.IsActive == true;
        _tiles.IsVisible = open is not null;
        if (open is not null)
        {
            _since.Show(Formats.When(open.Shift.OpenedAt, _entry!.Connection.Zone));
            _opening.Show(Amount(open.Row.OpeningCents));
            _revenue.Show(Amount(open.Row.RevenueCents));
            _expected.Show(Amount(open.Row.ExpectedCents));
        }

        _list.Refresh();
        UpdateActions();
    }

    /// <summary>The sales of one shift as a CSV file (also for the report of a shift).</summary>
    internal static async Task ExportAsync(Control owner, InfoBar message, ListEntry entry, ShiftState shift)
    {
        var day = Days.Of(shift.Shift.OpenedAt, entry.Connection.Zone);
        var name = SalesPage.CleanFileName($"TapSale {entry.Name} {ShiftService.NameOf(shift.Shift.Name)} {day:yyyy-MM-dd}.csv");
        if (await FilePicker.SaveAsync(owner, T("Verkäufe der Schicht exportieren", "Export the sales of the shift"), name, T("CSV-Tabelle", "CSV table"), ".csv") is { } file)
        {
            await PageActions.RunAsync(message, () => File.WriteAllBytesAsync(file, SaleService.ExportCsv(entry.Key, new SaleFilter(ShiftId: shift.Shift.Id))),
                F("Gespeichert: {0}", "Saved: {0}", Path.GetFileName(file)));
        }
    }

    private string Amount(long cents) => Formats.Amount(cents, Currency);

    private void View(ShiftState shift)
    {
        if (_entry is { } entry)
        {
            Ui.MainOf(this)?.ShowShift(entry.Key, shift.Shift.Id);
        }
    }

    private void WithChosen(Action<ShiftState> run)
    {
        if (_list.Table.SelectedItem is { } shift && _entry is not null)
        {
            run(shift);
        }
    }

    private void UpdateActions()
    {
        var shift = _list.Table.SelectedItem;
        _view.IsEnabled = shift is not null;
        _sales.IsEnabled = _export.IsEnabled = shift is { Row: { SaleCount: > 0 } or { CancellationCount: > 0 } };
    }

    private void OnDataChanged(object? sender, DataChange change)
    {
        if (_refreshPosted)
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

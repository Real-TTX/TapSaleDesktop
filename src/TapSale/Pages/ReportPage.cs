using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Pages;

/// <summary>
/// "Auswertung": the numbers of the open list for chosen days – revenue, sales, average, by product, day, seller and shift. Computed by the domain from the sales
/// known here, so they are the same as at the server and work without a network. A second one of it shows a single shift (<see cref="LoadShift"/>): its drawer, and
/// the numbers of its sales whenever they were.
/// </summary>
internal sealed class ReportPage : UserControl
{
    private readonly PageFrame _frame = new(T("Auswertung", "Report"));
    private readonly PeriodPicker _period = new();
    private readonly StatTile _revenue = new("currency", T("Einnahmen", "Revenue"));
    private readonly StatTile _sales = new("list", T("Verkäufe", "Sales"));
    private readonly StatTile _average = new("calculator", T("Im Schnitt", "On average"));
    private readonly StatTile _cancelled = new("undo", T("Stornos", "Cancellations"), Tone.Muted);
    private readonly InfoBar _refused = new() { Margin = new Thickness(0) };
    private readonly StackPanel _parts = new() { Spacing = 22 };
    private ListEntry? _entry;
    private readonly bool _isOfShift;
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _shiftSales = Ui.Button("list", T("Verkäufe", "Sales"), "MatButton.Primary");
    private readonly Button _shiftExport = Ui.Button("download", T("CSV exportieren", "Export CSV"));
    private ListKey _shiftList;
    private Guid _shiftId;
    private bool _refreshPosted;

    public ReportPage()
        : this(isOfShift: false)
    {
    }

    /// <param name="isOfShift">The report of one shift, a page on top of another.</param>
    public ReportPage(bool isOfShift)
    {
        _isOfShift = isOfShift;
        _period.Today = () => _entry is { } entry ? ReportService.Today(entry.Key) : AppClock.Today;
        _period.Changed += (_, _) => Refresh();
        _period.Margin = new Thickness(0, 0, 0, 4);
        var tiles = new TileGrid { FixedColumns = 4, Children = { _revenue, _sales, _average, _cancelled } };
        if (isOfShift)
        {
            _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
            _shiftSales.Click += (_, _) => Ui.MainOf(this)?.ShowSalesOf(_shiftList, _shiftId);
            _shiftExport.Click += async (_, _) =>
            {
                if (_entry is { } entry && ShiftService.Find(_shiftList.ConnectionId, _shiftId) is { } shift)
                {
                    await ShiftsPage.ExportAsync(this, _frame.Message, entry, shift);
                }
            };
            _frame.SetFooter(new ActionBar { Children = { _shiftSales, _back, _shiftExport } });
        }
        else
        {
            _frame.SetToolbar(_period);
        }

        _frame.Body = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Spacing = 22, MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 14, 20), Children = { tiles, _refused, _parts } },
        };
        Content = _frame;
        Ui.WhileShown(this, () => DataEvents.Changed += OnDataChanged, () => DataEvents.Changed -= OnDataChanged, Refresh);
    }

    internal PeriodPicker Period => _period;

    internal string RevenueText => _revenue.Value;

    internal string AverageText => _average.Value;

    internal string SalesText => _sales.Value;

    internal Button ShiftSalesButton => _shiftSales;

    internal Button ShiftExportButton => _shiftExport;

    internal string TitleText => _frame.TitleText.Text ?? "";

    /// <summary>The report on the screen (tests).</summary>
    internal Report Report { get; private set; } = new();

    /// <summary>The shift this page is about.</summary>
    public void LoadShift(ListKey list, Guid shiftId)
    {
        (_shiftList, _shiftId) = (list, shiftId);
        _frame.Message.Hide();
        Refresh();
    }

    public void Refresh()
    {
        if (_isOfShift)
        {
            RefreshShift();
            return;
        }

        _entry = ListService.Current;
        _frame.ShowTools(_entry is not null);
        _parts.Children.Clear();
        if (_entry is not { } entry)
        {
            _frame.Subtitle = T("Noch keine Verkaufsliste.", "No sale list yet.");
            return;
        }

        var (from, to) = _period.Days;
        Report = ReportService.Build(entry.Key, from, to);
        _frame.Subtitle = entry.CanEdit ? F("An „{0}“.", "At “{0}”.", entry.Name) : F("Deine Verkäufe an „{0}“.", "Your sales at “{0}”.", entry.Name);
        ShowNumbers(entry, _period.Text);
    }

    private void RefreshShift()
    {
        _entry = ListService.Find(_shiftList);
        _parts.Children.Clear();
        _refused.Hide();
        var shift = ShiftService.Find(_shiftList.ConnectionId, _shiftId);
        _shiftSales.IsEnabled = _shiftExport.IsEnabled = shift is { Row: { SaleCount: > 0 } or { CancellationCount: > 0 } };
        if (_entry is not { } entry || shift is null)
        {
            _frame.TitleText.Text = T("Kassenschicht", "Cash shift");
            _frame.Subtitle = T("Diese Schicht gibt es nicht mehr.", "This shift no longer exists.");
            _shiftSales.IsEnabled = _shiftExport.IsEnabled = false;
            Report = new Report();
            return;
        }

        var zone = entry.Connection.Zone;
        Report = ReportService.Build(entry.Key, shiftId: _shiftId);
        _frame.TitleText.Text = ShiftService.NameOf(shift.Shift.Name);
        _frame.Subtitle = F("Kassenschicht von {0} an „{1}“.", "Cash shift of {0} at “{1}”.", shift.Shift.Seller.Name, entry.Name);
        var row = shift.Row;
        _parts.Children.Add(Ui.Card(new MatFacts
        {
            Facts =
            [
                new MatFact(T("Beginn", "Opened"), Formats.When(row.OpenedAt, zone)),
                new MatFact(T("Ende", "Closed"), row.ClosedAt is { } closed ? Formats.When(closed, zone) : T("läuft noch", "still open")),
                new MatFact(T("Wechselgeld", "Opening cash"), Formats.Amount(row.OpeningCents, entry.Currency)),
                new MatFact(T("Soll in der Kasse", "Should be in the drawer"), Formats.Amount(row.ExpectedCents, entry.Currency)),
                new MatFact(T("Gezählt", "Counted"), row.CountedCents is { } counted ? Formats.Amount(counted, entry.Currency) : "–"),
                new MatFact(T("Differenz", "Difference"), row.DifferenceCents is { } difference ? Formats.Signed(difference, entry.Currency) : "–"),
            ],
        }, new Thickness(20, 14)));
        ShowNumbers(entry, null);
    }

    private void ShowNumbers(ListEntry entry, string? period)
    {
        _revenue.Show(Formats.Amount(Report.RevenueCents, entry.Currency), period);
        _sales.Show(Formats.Count(Report.SaleCount));
        _average.Show(Formats.Amount(ReportService.AverageCents(Report), entry.Currency), T("je Verkauf", "per sale"));
        _cancelled.Show(Formats.Count(Report.CancellationCount));
        var refused = RefusedService.Of(entry.Key);
        if (refused.Count > 0 && !_isOfShift)
        {
            _refused.Show(F("{0} nicht übertragene Verkäufe ({1}) sind hier nicht enthalten.", "{0} sales that were not transferred ({1}) are not included here.", refused.Count, Formats.Amount(refused.TotalCents, entry.Currency)), InfoSeverity.Warning);
        }
        else
        {
            _refused.Hide();
        }

        if (Report.ByProduct.Count == 0 && Report.ByShift.Count == 0)
        {
            _parts.Children.Add(new EmptyState("chart-bar", T("Keine Verkäufe", "No sales"), T("In diesen Tagen wurde nichts verkauft.", "Nothing was sold on these days.")));
            return;
        }

        if (Report.ByProduct.Count == 0 && _isOfShift)
        {
            _parts.Children.Add(new EmptyState("chart-bar", T("Keine Verkäufe", "No sales"), T("In dieser Schicht wurde nichts verkauft.", "Nothing was sold in this shift.")));
            return;
        }

        var highest = Math.Max(1, Report.ByProduct.Select(row => Math.Abs(row.RevenueCents)).DefaultIfEmpty(1).Max());
        Add(T("Nach Produkt", "By product"), [T("Produkt", "Product"), T("Menge", "Quantity"), T("Einnahmen", "Revenue")],
            Report.ByProduct.Select(row => new Row(row.Name, [Formats.Count(row.Quantity), Formats.Amount(row.RevenueCents, entry.Currency)], row.RevenueCents / (double)highest)));
        if (Report.ByDay.Count > 1)
        {
            var best = Math.Max(1, Report.ByDay.Max(row => Math.Abs(row.RevenueCents)));
            Add(T("Nach Tag", "By day"), [T("Tag", "Day"), T("Verkäufe", "Sales"), T("Einnahmen", "Revenue")],
                Report.ByDay.Select(row => new Row(DayText(row.Date), [Formats.Count(row.SaleCount), Formats.Amount(row.RevenueCents, entry.Currency)], row.RevenueCents / (double)best)));
        }

        if (entry.CanEdit && Report.BySeller.Count > 1)
        {
            var best = Math.Max(1, Report.BySeller.Max(row => Math.Abs(row.RevenueCents)));
            Add(T("Nach Verkäufer", "By seller"), [T("Verkäufer", "Seller"), T("Verkäufe", "Sales"), T("Einnahmen", "Revenue")],
                Report.BySeller.Select(row => new Row(row.Seller.Name, [Formats.Count(row.SaleCount), Formats.Amount(row.RevenueCents, entry.Currency)], row.RevenueCents / (double)best)));
        }

        if (Report.ByTax.Any(row => row.TaxRate is not null))
        {
            Add(T("Nach Steuersatz", "By tax rate"), [T("Steuersatz", "Tax rate"), T("Netto", "Net"), T("MwSt.", "VAT"), T("Einnahmen", "Revenue")],
                Report.ByTax.Select(row => new Row(row.TaxRate is { } rate ? TaxRates.Format(rate, MatLanguage.Code) : T("Ohne Steuersatz", "Without a tax rate"),
                    [Formats.Amount(row.NetCents, entry.Currency), Formats.Amount(row.TaxCents, entry.Currency), Formats.Amount(row.GrossCents, entry.Currency)], null)));
        }

        if (Report.ByShift.Count > 0 && !_isOfShift)
        {
            AddShifts(entry);
        }
    }

    private static string DayText(DateOnly day) =>
        $"{System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(day.DayOfWeek).TrimEnd('.')}, {Formats.Day(day)}";

    private void AddShifts(ListEntry entry)
    {
        var zone = entry.Connection.Zone;
        Add(T("Schichten", "Shifts"), [T("Schicht", "Shift"), T("Wechselgeld", "Opening"), T("Einnahmen", "Revenue"), T("Soll", "Expected"), T("Gezählt", "Counted"), T("Differenz", "Difference")],
            Report.ByShift.Select(row => new Row(
                $"{ShiftService.NameOf(row.Name)} · {row.Seller.Name}",
                [
                    Formats.Amount(row.OpeningCents, entry.Currency), Formats.Amount(row.RevenueCents, entry.Currency), Formats.Amount(row.ExpectedCents, entry.Currency),
                    row.CountedCents is { } counted ? Formats.Amount(counted, entry.Currency) : T("offen", "open"),
                    row.DifferenceCents is { } difference ? Formats.Signed(difference, entry.Currency) : "–",
                ],
                null,
                $"{Formats.When(row.OpenedAt, zone)} – {(row.ClosedAt is { } closed ? Formats.Time(closed, zone) : T("jetzt", "now"))}",
                row.DifferenceCents is null or 0 ? null : "Mat.WarningText",
                () => Ui.MainOf(this)?.ShowShift(entry.Key, row.ShiftId))));
    }

    /// <param name="Name">What the row is about.</param>
    /// <param name="Values">Its numbers.</param>
    /// <param name="Share">How long its bar is (0 … 1); null: no bar.</param>
    /// <param name="Detail">A second line under the name.</param>
    /// <param name="LastColor">The colour of the last number.</param>
    /// <param name="Open">What a click on the name opens; null: it is only text.</param>
    private sealed record Row(string Name, string[] Values, double? Share, string? Detail = null, string? LastColor = null, Action? Open = null);

    private void Add(string title, string[] headers, IEnumerable<Row> rows)
    {
        var columns = $"*{string.Concat(Enumerable.Repeat(",Auto", headers.Length - 1))}";
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
        var line = 0;
        void Put(Control control, int column)
        {
            if (column > 0)
            {
                control.HorizontalAlignment = HorizontalAlignment.Right;
                control.Margin = new Thickness(30, 0, 0, 0);
            }

            control.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(Ui.Cell(control, line, column));
        }

        void NewLine(double height)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto) { MinHeight = height });
        }

        NewLine(30);
        for (var column = 0; column < headers.Length; column++)
        {
            Put(new TextBlock { Text = headers[column], FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted"), column);
        }

        foreach (var row in rows)
        {
            line++;
            NewLine(1);
            grid.Children.Add(Ui.Cell(Ui.Line(new Thickness(0, 4)), line, 0, headers.Length));
            line++;
            NewLine(34);
            Control label = new TextBlock { Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            if (row.Open is { } open)
            {
                var link = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0) }.Themed("MatButton.Link");
                link.Click += (_, _) => open();
                label = link;
            }

            var name = new StackPanel { Spacing = 5, Children = { label } };
            if (row.Detail is not null)
            {
                name.Children.Add(new TextBlock { Text = row.Detail }.Themed("MatText.Faint"));
            }

            if (row.Share is { } share)
            {
                name.Children.Add(Bar(share));
            }

            Put(name, 0);
            for (var column = 0; column < row.Values.Length; column++)
            {
                var isLast = column == row.Values.Length - 1;
                var value = new TextBlock { Text = row.Values[column], FontWeight = isLast ? FontWeight.SemiBold : FontWeight.Normal };
                if (isLast && row.LastColor is not null)
                {
                    value.Use(TextBlock.ForegroundProperty, row.LastColor);
                }

                Put(value, column + 1);
            }
        }

        AutomationProperties.SetName(grid, title);
        _parts.Children.Add(new StackPanel { Spacing = 10, Children = { new TextBlock { Text = title }.Themed("MatText.SectionTitle"), Ui.Card(grid, new Thickness(20, 10, 20, 12)) } });
    }

    /// <summary>The share of a row as a thin bar under its name.</summary>
    private static Control Bar(double share)
    {
        var width = Math.Clamp(Math.Abs(share), 0.004, 1);
        var bar = new Border { Height = 6, CornerRadius = new CornerRadius(3) }.Use(Border.BackgroundProperty, share < 0 ? "Mat.Danger" : "Mat.Accent");
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3) }.Use(Border.BackgroundProperty, "Mat.Surface3");
        return new Grid
        {
            // at the left, not longer than this in a wide window
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star) { MaxWidth = 460 }],
            Children = { track, new Grid { ColumnDefinitions = [new ColumnDefinition(width, GridUnitType.Star), new ColumnDefinition(1 - width, GridUnitType.Star)], Children = { bar } } },
        };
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

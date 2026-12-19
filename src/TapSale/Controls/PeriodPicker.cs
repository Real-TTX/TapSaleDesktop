using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;

namespace TapSale.Controls;

/// <summary>The days a history or a report looks at: today, yesterday, the last 7 or 30 days, everything, or two dates of one's own (both count).</summary>
internal sealed class PeriodPicker : StackPanel
{
    private const int OwnDays = 5;

    private readonly ComboBox _choice = new() { MinWidth = 170 };
    private readonly CalendarDatePicker _from = DateBox(T("Von", "From"));
    private readonly CalendarDatePicker _to = DateBox(T("Bis", "To"));
    private readonly StackPanel _own = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
    private bool _isLoading;

    public PeriodPicker(int selected = 0)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        _choice.ItemsSource = new[] { T("Heute", "Today"), T("Gestern", "Yesterday"), T("Letzte 7 Tage", "Last 7 days"), T("Letzte 30 Tage", "Last 30 days"), T("Alle Tage", "All days"), T("Zeitraum …", "Period …") };
        _choice.SelectedIndex = selected;
        AutomationProperties.SetName(_choice, T("Zeitraum", "Period"));
        _own.Children.Add(_from);
        _own.Children.Add(Ui.Text("–"));
        _own.Children.Add(_to);
        Children.Add(_choice);
        Children.Add(_own);
        _choice.SelectionChanged += (_, _) =>
        {
            if (_choice.SelectedIndex == OwnDays && _from.SelectedDate is null && _to.SelectedDate is null)
            {
                _isLoading = true;
                _from.SelectedDate = _to.SelectedDate = Today().ToDateTime(TimeOnly.MinValue);
                _isLoading = false;
            }

            _own.IsVisible = _choice.SelectedIndex == OwnDays;
            Raise();
        };
        _from.SelectedDateChanged += (_, _) => Raise();
        _to.SelectedDateChanged += (_, _) => Raise();
    }

    public event EventHandler? Changed;

    /// <summary>Today in the zone of the person of the list.</summary>
    public Func<DateOnly> Today { get; set; } = () => Core.Infrastructure.AppClock.Today;

    public ComboBox Choice => _choice;

    public CalendarDatePicker FromBox => _from;

    public CalendarDatePicker ToBox => _to;

    public (DateOnly? From, DateOnly? To) Days
    {
        get
        {
            var today = Today();
            return _choice.SelectedIndex switch
            {
                0 => (today, today),
                1 => (today.AddDays(-1), today.AddDays(-1)),
                2 => (today.AddDays(-6), today),
                3 => (today.AddDays(-29), today),
                OwnDays => Ordered(Day(_from), Day(_to)),
                _ => (null, null),
            };
        }
    }

    /// <summary>"Heute", "12.12.2026 – 14.12.2026", "Alle Tage".</summary>
    public string Text => _choice.SelectedIndex != OwnDays
        ? (string)_choice.SelectedItem!
        : Days switch
        {
            ({ } from, { } to) when from == to => Formats.Day(from),
            ({ } from, { } to) => $"{Formats.Day(from)} – {Formats.Day(to)}",
            ({ } from, null) => F("ab {0}", "from {0}", Formats.Day(from)),
            (null, { } to) => F("bis {0}", "until {0}", Formats.Day(to)),
            _ => T("Alle Tage", "All days"),
        };

    private static (DateOnly?, DateOnly?) Ordered(DateOnly? from, DateOnly? to) => from > to ? (to, from) : (from, to);

    private static DateOnly? Day(CalendarDatePicker box) => box.SelectedDate is { } date ? DateOnly.FromDateTime(date) : null;

    private void Raise()
    {
        if (!_isLoading)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static CalendarDatePicker DateBox(string name)
    {
        var box = new CalendarDatePicker
        {
            Watermark = name,
            SelectedDateFormat = CalendarDatePickerFormat.Custom,
            CustomDateFormatString = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern,
            MinWidth = 140,
        };
        AutomationProperties.SetName(box, name);
        return box;
    }
}

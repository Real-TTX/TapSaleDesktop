using System.Globalization;
using MatDesktop;
using TapSale.Core.Infrastructure;

namespace TapSale.Controls;

/// <summary>
/// Numbers, amounts and times in the culture of the app (<see cref="CultureInfo.CurrentCulture"/>) for every page: "1.204", "12,50 €", "Heute, 10:24",
/// "Gestern, 20:00" (German; "€12.50", "Today, 10:24 AM" in English). Times are local and measured against <see cref="AppClock"/> (pinned in the snapshots).
/// </summary>
public static class Formats
{
    /// <summary>The German culture (de-DE).</summary>
    public static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>The culture of every number and date a person reads: the app's (MatLanguage sets it at the start).</summary>
    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>"1.204" (German thousands).</summary>
    public static string Count(long count) => count.ToString("N0", Culture);

    /// <summary>"12,50 €" / "€12.50", in the currency of the list.</summary>
    public static string Amount(long cents, Currency currency) => Money.Format(cents, currency, MatLanguage.Code);

    /// <summary>What was typed so far with the sign of its currency: "12,5 €" / "€12.5".</summary>
    public static string Typed(string text, Currency currency) =>
        MatLanguage.IsGerman ? $"{text}\u00a0{currency.Sign}" : currency.Sign.Length > 1 ? $"{currency.Sign}\u00a0{text}" : $"{currency.Sign}{text}";

    /// <summary>An amount with its sign, for a difference: "+1,00 €", "-0,50 €", "0,00 €".</summary>
    public static string Signed(long cents, Currency currency) => cents > 0 ? $"+{Amount(cents, currency)}" : Amount(cents, currency);

    /// <summary>"19.12.2026" / the culture's short date.</summary>
    public static string Day(DateOnly day) => day.ToString(MatLanguage.IsGerman ? "dd.MM.yyyy" : "d", Culture);

    /// <summary>"17:30" / "5:30 PM".</summary>
    public static string Time(DateTimeOffset value, TimeZoneInfo? zone = null) => In(value, zone).ToString(MatLanguage.IsGerman ? "HH:mm" : "t", Culture);

    /// <summary>"Heute, 10:24", "Gestern, 20:00", "Morgen, 20:00", "Mo., 16.11., 20:00" (this week), "12.11.2025, 09:14".</summary>
    public static string When(DateTimeOffset value, TimeZoneInfo? zone = null)
    {
        var local = In(value, zone);
        var today = DateOnly.FromDateTime(In(AppClock.UtcNow, zone).Date);
        var time = local.ToString(MatLanguage.IsGerman ? "HH:mm" : "t", Culture);
        var days = DateOnly.FromDateTime(local.Date).DayNumber - today.DayNumber;
        return days switch
        {
            0 => F("Heute, {0}", "Today, {0}", time),
            -1 => F("Gestern, {0}", "Yesterday, {0}", time),
            1 => F("Morgen, {0}", "Tomorrow, {0}", time),
            > 1 and < 7 => F("{0}., {1}, {2}", "{0}, {1}, {2}", Culture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek).TrimEnd('.'), DayAndMonth(local), time),
            _ => local.Year == today.Year ? $"{DayAndMonth(local)}, {time}" : $"{local.ToString(MatLanguage.IsGerman ? "dd.MM.yyyy" : "d", Culture)}, {time}",
        };
    }

    /// <summary>The moment in the zone of the person (a list at a server counts its days there), else of this computer.</summary>
    private static DateTimeOffset In(DateTimeOffset value, TimeZoneInfo? zone) => zone is null ? value.ToLocalTime() : TimeZoneInfo.ConvertTime(value, zone);

    /// <summary>"16.11." in German, the culture's short day and month in English ("Nov 16", "16 Nov").</summary>
    private static string DayAndMonth(DateTimeOffset local) =>
        local.ToString(MatLanguage.IsGerman ? "dd.MM." : Culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal), Culture);

    /// <summary><see cref="When"/> or "–".</summary>
    public static string When(DateTimeOffset? value) => value is { } moment ? When(moment) : "–";
}

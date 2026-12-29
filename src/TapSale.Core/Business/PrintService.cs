using System.Diagnostics.CodeAnalysis;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Core.Printing;

namespace TapSale.Core.Business;

/// <summary>
/// The receipt of a sale on paper: on any printer of the system – a receipt printer with its driver, or a sheet of A4. The rows come from the domain
/// (<see cref="Receipt"/>); the app lays them out (<see cref="Drawer"/>). A sale is booked before anything is printed: paper that is out never loses one.
/// </summary>
public static class PrintService
{
    private static IPrinterSystem? _system;

    /// <summary>The system's printing (the tests and pictures put <see cref="SamplePrinterSystem"/> here; null: the platform's again).</summary>
    [AllowNull]
    public static IPrinterSystem System
    {
        get => _system ??= OperatingSystem.IsWindows() ? new GdiPrinterSystem() : OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() ? new CupsPrinterSystem() : new NoPrinterSystem();
        set => _system = value;
    }

    /// <summary>Lays rows out for a width in points; the app sets it at the start.</summary>
    public static Func<IReadOnlyList<ReceiptRow>, double, IPrintSheet>? Drawer { get; set; }

    /// <summary>The printers, the default one first; empty when the system has none.</summary>
    public static IReadOnlyList<PrinterInfo> Printers()
    {
        try
        {
            return [.. System.GetPrinters().OrderByDescending(printer => printer.IsDefault).ThenBy(printer => printer.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception exception) when (exception is PrintFailedException or DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Error("The printers could not be read", exception);
            return [];
        }
    }

    /// <summary>The rows of the receipt of a sale.</summary>
    public static List<ReceiptRow> RowsOf(ListEntry entry, Sale sale) => Receipt.Rows(sale, entry.List, entry.Connection.Zone, CoreLanguage.Code);

    /// <summary>Prints the receipt of a sale on the printer of the settings, without holding up the window.</summary>
    /// <returns>The name of the printer.</returns>
    public static Task<string> PrintAsync(ListKey key, Sale sale)
    {
        var entry = ListService.Get(key);
        return PrintAsync(RowsOf(entry, sale), F("TapSale Beleg {0}", "TapSale receipt {0}", Receipt.Number(sale.Id)), T("Der Verkauf ist gebucht.", "The sale is booked."));
    }

    /// <summary>"Probedruck": a receipt of nothing that was sold, to see the printer, the width and the letters.</summary>
    public static Task<string> PrintTestAsync() => PrintAsync(SampleRows(ListService.Current, null), T("TapSale Probedruck", "TapSale test print"), "");

    /// <summary>How a receipt of a list looks, for the screen: two of its products between the texts that are being typed. Without products it is the one of the test print.</summary>
    public static List<ReceiptRow> PreviewRows(ListEntry entry, ReceiptTexts texts)
    {
        var lines = ListService.ProductsOf(entry.List, withArchived: false).Where(product => product is { Kind: ProductKind.Product, PriceCents: > 0 }).DistinctBy(product => product.TaxRate).Take(2)
            .Select((product, index) => new SaleLine { Name = product.Name, PriceCents = product.PriceCents, TaxRate = product.TaxRate, Quantity = 2 - index, TotalCents = (2 - index) * product.PriceCents }).ToList();
        if (lines.Count == 0)
        {
            return SampleRows(entry, texts);
        }

        var list = entry.List with { };
        (list.ReceiptHeader, list.ReceiptFooter) = (texts.Header, texts.Footer);
        var sale = new Sale { Id = new Guid("1a2b3c4d-0000-4000-8000-000000000000"), Seller = entry.Connection.Person, Device = SettingsService.DeviceName, SoldAt = AppClock.UtcNow, Lines = lines, TotalCents = lines.Sum(line => line.TotalCents) };
        return Receipt.Rows(sale, list, entry.Connection.Zone, CoreLanguage.Code);
    }

    /// <summary>A receipt of a list on which nothing was sold, with its texts or those being typed (<paramref name="texts"/>).</summary>
    public static List<ReceiptRow> SampleRows(ListEntry? list, ReceiptTexts? texts)
    {
        var currency = list?.Currency ?? Currencies.Of(null);
        var sale = new Sale
        {
            Id = Guid.Empty,
            Seller = new PersonName { Name = T("Probedruck", "Test print") },
            Device = SettingsService.DeviceName,
            SoldAt = AppClock.UtcNow,
            TotalCents = 8 * currency.Unit,
            Lines =
            [
                new SaleLine { Name = T("Nichts verkauft", "Nothing was sold"), PriceCents = 3 * currency.Unit, Quantity = 2, TotalCents = 6 * currency.Unit },
                new SaleLine { Name = T("Buchstaben: ä ö ü ß é ñ ł", "Letters: é ñ ł à ø å"), PriceCents = 2 * currency.Unit, Quantity = 1, TotalCents = 2 * currency.Unit },
            ],
        };
        var paper = (list?.List ?? new SaleList { Name = "TapSale" }) with { };
        if (texts is not null)
        {
            (paper.ReceiptHeader, paper.ReceiptFooter) = (texts.Header, texts.Footer);
        }

        return Receipt.Rows(sale, paper, list?.Connection.Zone ?? TimeZoneInfo.Local, CoreLanguage.Code);
    }

    private static async Task<string> PrintAsync(IReadOnlyList<ReceiptRow> rows, string title, string stillTrue)
    {
        var settings = SettingsService.Get();
        var printers = Printers();
        var printer = settings.Printer.Length == 0 ? printers.FirstOrDefault() : printers.FirstOrDefault(known => known.Name == settings.Printer)
            ?? throw new BusinessException(F("Den Drucker „{0}“ gibt es nicht mehr. Wähle einen anderen in den Einstellungen unter „Belege“.", "The printer “{0}” is no longer there. Choose another one in the settings under “Receipts”.", settings.Printer));
        if (printer is null)
        {
            throw new BusinessException(T("Auf diesem Computer ist kein Drucker eingerichtet.", "No printer is set up on this computer."));
        }

        var drawer = Drawer ?? throw new InvalidOperationException("Nobody draws receipts.");
        try
        {
            await Task.Run(() => System.Print(new PrintJob(title, printer.Name, settings.Paper, width => drawer(rows, width))));
            return printer.Name;
        }
        catch (Exception exception) when (exception is PrintFailedException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"Printing on {printer.Name}", exception);
            throw new BusinessException(F("Nicht gedruckt: {0} {1}", "Not printed: {0} {1}", exception.Message, stillTrue).TrimEnd());
        }
    }
}

namespace TapSale.Core.Printing;

/// <summary>A printer of the system; <see cref="IsDefault"/> is the one the system prints to by default.</summary>
public sealed record PrinterInfo(string Name, bool IsDefault);

/// <summary>A band of a page as pixels: 32-bit BGRA (opaque), rows top-down.</summary>
public sealed record PrintRaster(int Width, int Height, byte[] Pixels);

/// <summary>A part of a sheet that goes on one page, in points from its top.</summary>
public readonly record struct PrintSlice(double Top, double Height);

/// <summary>
/// A receipt laid out for a width. The app draws it (Skia), the core knows only sizes, pixels and PDF bytes. Called from a worker thread: it must not touch the UI.
/// </summary>
public interface IPrintSheet
{
    double Width { get; }

    double Height { get; }

    /// <summary>The slices for pages of this height; a row is never cut in two.</summary>
    IReadOnlyList<PrintSlice> Slices(double pageHeight);

    /// <summary>Draws pixel rows of a slice on white.</summary>
    PrintRaster Render(PrintSlice slice, double dotsPerInch, int top, int height);

    /// <summary>Writes a PDF with one page per slice; the sheet begins at the given margins.</summary>
    void WritePdf(Stream output, IReadOnlyList<PrintSlice> slices, double pageWidth, double pageHeight, double left, double top);
}

/// <summary>
/// What to print: <paramref name="Layout"/> gets the width there is in points and answers the sheet. <paramref name="OutputFile"/>: into a file instead of the device (the
/// self test with "Microsoft Print to PDF").
/// </summary>
public sealed record PrintJob(string Title, string Printer, ReceiptPaper Paper, Func<double, IPrintSheet> Layout, string? OutputFile = null);

/// <summary>The system's printing: GDI on Windows, CUPS on macOS; tests put <see cref="SamplePrinterSystem"/> in its place.</summary>
public interface IPrinterSystem
{
    IReadOnlyList<PrinterInfo> GetPrinters();

    /// <summary>Sends the job; throws <see cref="PrintFailedException"/> when the system refuses it.</summary>
    void Print(PrintJob job);
}

/// <summary>The system refused a print job; the message names the reason.</summary>
public sealed class PrintFailedException(string message) : Exception(message);

/// <summary>What the paper is.</summary>
public enum ReceiptPaper
{
    /// <summary>As the printer is set up: its driver knows the width.</summary>
    Automatic = 0,

    /// <summary>A roll of 80 mm, 72 of them printed.</summary>
    Roll80 = 1,

    /// <summary>A roll of 58 mm, 48 of them printed.</summary>
    Roll58 = 2,
}

/// <summary>The widths of receipts in points.</summary>
public static class PaperWidths
{
    private const double Millimetre = 72 / 25.4;

    /// <summary>On a sheet (A4, Letter) a receipt stays as narrow as on a roll.</summary>
    public const double OnASheet = 76 * Millimetre;

    /// <summary>The widest paper that is taken for a roll: up to there a receipt fills it.</summary>
    private const double WidestRoll = 95 * Millimetre;

    public static double Points(double millimetres) => millimetres * Millimetre;

    /// <summary>The width of the receipt where so much can be printed.</summary>
    public static double For(ReceiptPaper paper, double printable) => paper switch
    {
        ReceiptPaper.Roll80 => Points(72),
        ReceiptPaper.Roll58 => Points(48),
        _ => printable <= WidestRoll ? printable : OnASheet,
    };
}

/// <summary>A system without printing (neither Windows nor macOS).</summary>
internal sealed class NoPrinterSystem : IPrinterSystem
{
    public IReadOnlyList<PrinterInfo> GetPrinters() => [];

    public void Print(PrintJob job) => throw new PrintFailedException(T("Dieses System bietet kein Drucken an.", "This system offers no printing."));
}

/// <summary>Printers that do not exist: the pictures and the self test show them (none of the machine appears), the tests print to them.</summary>
public sealed class SamplePrinterSystem : IPrinterSystem
{
    public List<PrinterInfo> Printers { get; } = [new(T("Bondrucker Theke", "Receipt printer"), true), new(T("Laserdrucker Büro", "Office laser printer"), false)];

    /// <summary>The printable width of each printer in points; a receipt printer has 72 mm.</summary>
    public double Printable { get; set; } = PaperWidths.Points(72);

    public List<(PrintJob Job, IPrintSheet Sheet)> Jobs { get; } = [];

    /// <summary>Set to make the next job fail like a printer without paper.</summary>
    public string? Failure { get; set; }

    public IReadOnlyList<PrinterInfo> GetPrinters() => Printers;

    public void Print(PrintJob job)
    {
        if (Failure is { } failure)
        {
            throw new PrintFailedException(failure);
        }

        Jobs.Add((job, job.Layout(PaperWidths.For(job.Paper, Printable))));
    }
}

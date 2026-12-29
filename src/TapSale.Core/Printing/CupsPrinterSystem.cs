using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TapSale.Core.Printing;

/// <summary>
/// Printing on macOS through CUPS (libcups, source-generated P/Invoke), the way of ThixPdf and ThixOffice: the receipt goes as a PDF on the paper the printer is set up with
/// (<c>cupsGetDestMediaDefault</c>: its size and margins), or on a piece of a roll as long as the receipt. The temporary file is deleted as soon as CUPS has read it.
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("linux")]
internal sealed unsafe partial class CupsPrinterSystem : IPrinterSystem
{
    private const string Library = "/usr/lib/libcups.2.dylib";

    static CupsPrinterSystem()
    {
        if (OperatingSystem.IsLinux())
        {
            NativeLibrary.SetDllImportResolver(typeof(CupsPrinterSystem).Assembly, (name, _, _) => name == Library ? NativeLibrary.Load("libcups.so.2") : IntPtr.Zero);
        }
    }

    public IReadOnlyList<PrinterInfo> GetPrinters()
    {
        CupsDestination* destinations = null;
        var count = cupsGetDests(&destinations);
        try
        {
            var printers = new List<PrinterInfo>();
            for (var index = 0; index < count; index++)
            {
                var destination = destinations[index];
                if (destination.Instance != IntPtr.Zero)
                {
                    continue; // an instance (lpoptions) of a printer listed anyway
                }

                if (Marshal.PtrToStringUTF8(destination.Name) is { Length: > 0 } name)
                {
                    printers.Add(new PrinterInfo(name, destination.IsDefault != 0));
                }
            }

            return printers;
        }
        finally
        {
            if (destinations is not null)
            {
                cupsFreeDests(count, destinations);
            }
        }
    }

    public void Print(PrintJob job)
    {
        var page = PageOf(job);
        var sheet = job.Layout(PaperWidths.For(job.Paper, page.Width - page.Left - page.Right));
        if (page.IsRoll)
        {
            page = page with { Height = sheet.Height + page.Top + page.Bottom };
        }

        var file = job.OutputFile ?? Path.Combine(Path.GetTempPath(), $"tapsale-print-{Guid.NewGuid():N}.pdf");
        using (var stream = File.Create(file))
        {
            sheet.WritePdf(stream, sheet.Slices(page.Height - page.Top - page.Bottom), page.Width, page.Height, page.Left, page.Top);
        }

        if (job.OutputFile is not null)
        {
            return; // into a file: the PDF is the result
        }

        CupsOption* options = null;
        var count = 0;
        try
        {
            if (page.Media(job.Paper) is { } media)
            {
                count = cupsAddOption("media", media, count, &options);
            }

            if (cupsPrintFile(job.Printer, file, job.Title, count, options) == 0)
            {
                throw new PrintFailedException(F("Der Drucker „{0}“ hat den Auftrag abgelehnt: {1}", "The printer “{0}” refused the job: {1}", job.Printer, Marshal.PtrToStringUTF8(cupsLastErrorString())));
            }
        }
        finally
        {
            if (options is not null)
            {
                cupsFreeOptions(count, options);
            }

            File.Delete(file);
        }
    }

    /// <summary>The paper of a job in points.</summary>
    internal readonly record struct Page(double Width, double Height, double Left, double Top, double Right, double Bottom, bool IsRoll)
    {
        /// <summary>The CUPS name of a paper chosen here; null: the printer keeps the one it is set up with.</summary>
        public string? Media(ReceiptPaper paper) => paper == ReceiptPaper.Automatic && !IsRoll ? null : string.Create(CultureInfo.InvariantCulture, $"Custom.{Width:0.##}x{Height:0.##}");
    }

    private static Page PageOf(PrintJob job)
    {
        if (job.Paper != ReceiptPaper.Automatic)
        {
            return Roll(job.Paper);
        }

        // hundredths of a millimetre; without an answer (an old queue) it is A4 with the usual margins
        return job.OutputFile is null && DefaultMedia(job.Printer) is { } media ? Of(media.Width, media.Length, media.Left, media.Top, media.Right, media.Bottom) : Of(21000, 29700, 600, 600, 600, 600);
    }

    internal static Page Roll(ReceiptPaper paper)
    {
        var (width, printed) = paper == ReceiptPaper.Roll58 ? (58d, 48d) : (80d, 72d);
        var side = PaperWidths.Points((width - printed) / 2);
        return new Page(PaperWidths.Points(width), 0, side, PaperWidths.Points(3), side, PaperWidths.Points(3), IsRoll: true);
    }

    /// <summary>A paper in hundredths of a millimetre; a narrow one is a roll.</summary>
    internal static Page Of(int width, int length, int left, int top, int right, int bottom)
    {
        static double Points(int hundredths) => PaperWidths.Points(hundredths / 100d);
        return new Page(Points(width), Points(length), Points(left), Points(top), Points(right), Points(bottom), IsRoll: width <= 10400);
    }

    private static CupsSize? DefaultMedia(string printer)
    {
        CupsDestination* destinations = null;
        var count = cupsGetDests(&destinations);
        var info = IntPtr.Zero;
        try
        {
            var destination = cupsGetDest(printer, null, count, destinations);
            if (destination is null || (info = cupsCopyDestInfo(IntPtr.Zero, destination)) == IntPtr.Zero)
            {
                return null;
            }

            CupsSize size;
            return cupsGetDestMediaDefault(IntPtr.Zero, destination, info, 0, &size) != 0 && size is { Width: > 2000, Length: > 2000 } ? size : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            if (info != IntPtr.Zero)
            {
                cupsFreeDestInfo(info);
            }

            if (destinations is not null)
            {
                cupsFreeDests(count, destinations);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CupsDestination
    {
        public IntPtr Name;
        public IntPtr Instance;
        public int IsDefault;
        public int OptionCount;
        public IntPtr Options;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CupsOption
    {
        public IntPtr Name;
        public IntPtr Value;
    }

    /// <summary><c>cups_size_t</c>: the name in 128 bytes, then the sizes in hundredths of a millimetre.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct CupsSize
    {
        public fixed byte Media[128];
        public int Width;
        public int Length;
        public int Bottom;
        public int Left;
        public int Right;
        public int Top;
    }

#pragma warning disable SA1300, IDE1006 // the C names of libcups
    [LibraryImport(Library)]
    private static partial int cupsGetDests(CupsDestination** destinations);

    [LibraryImport(Library)]
    private static partial void cupsFreeDests(int count, CupsDestination* destinations);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial CupsDestination* cupsGetDest(string name, string? instance, int count, CupsDestination* destinations);

    [LibraryImport(Library)]
    private static partial IntPtr cupsCopyDestInfo(IntPtr http, CupsDestination* destination);

    [LibraryImport(Library)]
    private static partial void cupsFreeDestInfo(IntPtr info);

    [LibraryImport(Library)]
    private static partial int cupsGetDestMediaDefault(IntPtr http, CupsDestination* destination, IntPtr info, uint flags, CupsSize* size);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int cupsAddOption(string name, string value, int count, CupsOption** options);

    [LibraryImport(Library)]
    private static partial void cupsFreeOptions(int count, CupsOption* options);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int cupsPrintFile(string printer, string file, string title, int optionCount, CupsOption* options);

    [LibraryImport(Library)]
    private static partial IntPtr cupsLastErrorString();
#pragma warning restore SA1300, IDE1006
}

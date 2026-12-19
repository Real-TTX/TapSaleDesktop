using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TapSale.Core.Printing;

/// <summary>
/// Printing on Windows through GDI (winspool + gdi32, source-generated P/Invoke: it works in the trimmed single-file build), the way of ThixPdf and ThixOffice, for a receipt:
/// the paper is the one the printer is set up with – its driver knows the width of the roll and where to cut –, and the sheet is drawn from the top left of what can be
/// printed, at the printer's resolution (at most 600 dpi), in bands of <see cref="BandHeight"/> rows.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class GdiPrinterSystem : IPrinterSystem
{
    private const int BandHeight = 1024;
    private const double MaxDotsPerInch = 600;
    private const uint PrinterEnumLocal = 0x2;
    private const uint PrinterEnumConnections = 0x4;
    private const int HorizontalPixels = 8;
    private const int VerticalPixels = 10;
    private const int LogPixelsX = 88;
    private const int LogPixelsY = 90;
    private const uint SourceCopy = 0x00CC0020;

    public IReadOnlyList<PrinterInfo> GetPrinters()
    {
        const uint flags = PrinterEnumLocal | PrinterEnumConnections;
        EnumPrinters(flags, null, 4, IntPtr.Zero, 0, out var needed, out _);
        if (needed == 0)
        {
            return [];
        }

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumPrinters(flags, null, 4, buffer, needed, out _, out var count))
            {
                throw new PrintFailedException(F("Die Drucker konnten nicht gelesen werden (Fehler {0}).", "The printers could not be read (error {0}).", Marshal.GetLastPInvokeError()));
            }

            var defaultName = DefaultPrinterName();
            var printers = new List<PrinterInfo>();
            var entries = (PrinterInfo4*)buffer;
            for (var index = 0; index < count; index++)
            {
                var name = Marshal.PtrToStringUni(entries[index].Name);
                if (!string.IsNullOrEmpty(name))
                {
                    printers.Add(new PrinterInfo(name, string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase)));
                }
            }

            return printers;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Print(PrintJob job)
    {
        var title = Marshal.StringToHGlobalUni(job.Title);
        var output = job.OutputFile is null ? IntPtr.Zero : Marshal.StringToHGlobalUni(job.OutputFile);
        var dc = IntPtr.Zero;
        try
        {
            dc = CreateDC(null, job.Printer, null, IntPtr.Zero);
            if (dc == IntPtr.Zero)
            {
                throw new PrintFailedException(F("Der Drucker „{0}“ ist nicht bereit.", "The printer “{0}” is not ready.", job.Printer));
            }

            double dotsX = GetDeviceCaps(dc, LogPixelsX);
            double dotsY = GetDeviceCaps(dc, LogPixelsY);
            var sheet = job.Layout(PaperWidths.For(job.Paper, GetDeviceCaps(dc, HorizontalPixels) / dotsX * 72));
            var info = new DocInfo { Size = sizeof(DocInfo), DocumentName = title, Output = output };
            if (StartDoc(dc, in info) <= 0)
            {
                throw new PrintFailedException(F("Der Drucker „{0}“ hat den Auftrag abgelehnt (Fehler {1}).", "The printer “{0}” refused the job (error {1}).", job.Printer, Marshal.GetLastPInvokeError()));
            }

            try
            {
                foreach (var slice in sheet.Slices(GetDeviceCaps(dc, VerticalPixels) / dotsY * 72))
                {
                    Check(StartPage(dc), job);
                    DrawSlice(dc, sheet, slice, dotsX, dotsY);
                    Check(EndPage(dc), job);
                }

                Check(EndDoc(dc), job);
            }
            catch
            {
                AbortDoc(dc);
                throw;
            }
        }
        finally
        {
            if (dc != IntPtr.Zero)
            {
                DeleteDC(dc);
            }

            Marshal.FreeHGlobal(title);
            if (output != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(output);
            }
        }
    }

    private static void Check(int result, PrintJob job)
    {
        if (result <= 0)
        {
            throw new PrintFailedException(F("Der Drucker „{0}“ hat den Auftrag nicht angenommen.", "The printer “{0}” did not take the job.", job.Printer));
        }
    }

    private static void DrawSlice(IntPtr dc, IPrintSheet sheet, PrintSlice slice, double dotsX, double dotsY)
    {
        var dpi = Math.Min(Math.Max(dotsX, dotsY), MaxDotsPerInch);
        var pixelHeight = (int)Math.Ceiling(slice.Height / 72 * dpi);
        var targetWidth = (int)Math.Round(sheet.Width / 72 * dotsX);
        for (var top = 0; top < pixelHeight; top += BandHeight)
        {
            var band = sheet.Render(slice, dpi, top, Math.Min(BandHeight, pixelHeight - top));
            var targetTop = (int)Math.Round(top * dotsY / dpi);
            var targetBottom = (int)Math.Round((top + band.Height) * dotsY / dpi);
            var header = new BitmapInfoHeader
            {
                Size = sizeof(BitmapInfoHeader),
                Width = band.Width,
                Height = -band.Height, // rows top-down
                Planes = 1,
                BitCount = 32,
            };
            fixed (byte* pixels = band.Pixels)
            {
                StretchDIBits(dc, 0, targetTop, targetWidth, targetBottom - targetTop, 0, 0, band.Width, band.Height, pixels, &header, 0, SourceCopy);
            }
        }
    }

    private static string? DefaultPrinterName()
    {
        uint size = 0;
        GetDefaultPrinter(null, ref size);
        if (size == 0)
        {
            return null;
        }

        var buffer = new char[size];
        fixed (char* chars = buffer)
        {
            return GetDefaultPrinter(chars, ref size) ? new string(chars) : null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo4
    {
        public IntPtr Name;
        public IntPtr Server;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DocInfo
    {
        public int Size;
        public IntPtr DocumentName;
        public IntPtr Output;
        public IntPtr DataType;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumPrinters(uint flags, string? name, uint level, IntPtr buffer, uint size, out uint needed, out uint returned);

    [LibraryImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDefaultPrinter(char* buffer, ref uint size);

    [LibraryImport("gdi32.dll", EntryPoint = "CreateDCW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateDC(string? driver, string device, string? output, IntPtr devMode);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr dc);

    [LibraryImport("gdi32.dll", EntryPoint = "StartDocW", SetLastError = true)]
    private static partial int StartDoc(IntPtr dc, in DocInfo info);

    [LibraryImport("gdi32.dll")]
    private static partial int EndDoc(IntPtr dc);

    [LibraryImport("gdi32.dll")]
    private static partial int AbortDoc(IntPtr dc);

    [LibraryImport("gdi32.dll")]
    private static partial int StartPage(IntPtr dc);

    [LibraryImport("gdi32.dll")]
    private static partial int EndPage(IntPtr dc);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDeviceCaps(IntPtr dc, int index);

    [LibraryImport("gdi32.dll")]
    private static partial int StretchDIBits(IntPtr dc, int x, int y, int width, int height, int sourceX, int sourceY, int sourceWidth, int sourceHeight, void* bits, BitmapInfoHeader* info, uint usage, uint operation);
}

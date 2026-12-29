using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using TapSale.Core.Printing;

namespace TapSale.Printing;

/// <summary>
/// A receipt as it is printed: the rows of the domain laid out for a width and drawn with Skia – pixels for GDI and for the preview, a PDF for CUPS. The letters are those of
/// the system, black on white, and grow with the paper; words that do not fit go on in the next line, an amount always stands whole at the right.
/// </summary>
internal sealed class ReceiptSheet : IPrintSheet, IDisposable
{
    private const double Smallest = 7.5;
    private const double Largest = 10;

    /// <summary>So many letters of the size fit in the width, roughly: 9.7 points on a roll of 80 mm.</summary>
    private const double LettersPerWidth = 21;

    /// <summary>One line of the paper: its texts, where they begin, and what it is drawn with.</summary>
    private sealed record Line(double Height, bool IsRule, bool IsStrong, (string Text, float Left)[] Texts, QrCode? Code = null);

    /// <summary>A QR code in points: 40 mm wide where there is room, at least the 30 mm the DSFinV-K wants, with its light border.</summary>
    private double CodeSize => Math.Min(Right, 40 / 25.4 * 72);

    private readonly SKTypeface _regular = Face(SKFontStyle.Normal);
    private readonly SKTypeface _bold = Face(SKFontStyle.Bold);
    private readonly Dictionary<int, SKTypeface?> _others = [];
    private readonly List<(Line Line, double Top)> _lines = [];
    private readonly double _size;

    public ReceiptSheet(IReadOnlyList<ReceiptRow> rows, double width)
    {
        Width = width;
        _size = Math.Clamp(width / LettersPerWidth, Smallest, Largest);
        foreach (var row in rows)
        {
            foreach (var line in Lay(row))
            {
                _lines.Add((line, Height));
                Height += line.Height;
            }
        }
    }

    public double Width { get; }

    public double Height { get; private set; }

    private static SKTypeface Face(SKFontStyle style) => SKTypeface.FromFamilyName(OperatingSystem.IsMacOS() ? "Helvetica Neue" : OperatingSystem.IsLinux() ? MatDesktop.MatFonts.Sans : "Segoe UI", style) ?? SKTypeface.Default;

    /// <summary>The last point at the right stays free: a printer that rounds the width down would cut the currency sign.</summary>
    private double Right => Width - 1;

    private double SizeOf(bool isStrong) => isStrong ? _size * 1.3 : _size;

    // ---- Laying out ------------------------------------------------------------------------------------------------

    private IEnumerable<Line> Lay(ReceiptRow row)
    {
        var size = SizeOf(row.Strong);
        var height = size * 1.32;
        if (row.Kind == ReceiptRowKind.Line)
        {
            return [new Line(_size * 0.9, true, false, [])];
        }

        if (row.Kind == ReceiptRowKind.Code)
        {
            return [new Line(CodeSize, false, false, [], QrCode.Of(row.Left))];
        }

        // the spaces before a text set it in
        var indent = (float)((row.Left.Length - row.Left.TrimStart(' ').Length) * size * 0.4);
        var lines = Words(row.Left.Trim(), Right - indent, row.Strong);
        if (row.Kind == ReceiptRowKind.Center)
        {
            return lines.Select(text => new Line(height, false, row.Strong, [(text, (float)Math.Max(0, (Right - Measure(text, row.Strong)) / 2))]));
        }

        var laid = lines.Select(text => new Line(height, false, row.Strong, [(text, indent)])).ToList();
        if (row.Kind == ReceiptRowKind.Pair && row.Right is { Length: > 0 } right)
        {
            var left = (float)(Right - Measure(right, row.Strong));
            if (indent + Measure(lines[^1], row.Strong) + size * 0.6 <= left)
            {
                laid[^1] = laid[^1] with { Texts = [laid[^1].Texts[0], (right, left)] };
            }
            else
            {
                laid.Add(new Line(height, false, row.Strong, [(right, Math.Max(0, left))]));
            }
        }

        return laid;
    }

    /// <summary>The words in lines of at most this width; a word that is longer is cut.</summary>
    private List<string> Words(string text, double width, bool isStrong)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var word = part;
            if (line.Length > 0 && Measure($"{line} {word}", isStrong) <= width)
            {
                line = $"{line} {word}";
                continue;
            }

            if (line.Length > 0)
            {
                lines.Add(line);
            }

            while (Measure(word, isStrong) > width && word.Length > 1)
            {
                var length = word.Length - 1;
                while (length > 1 && Measure(word[..length], isStrong) > width)
                {
                    length--;
                }

                if (char.IsHighSurrogate(word[length - 1]) && length > 1)
                {
                    length--;
                }

                lines.Add(word[..length]);
                word = word[length..];
            }

            line = word;
        }

        lines.Add(line);
        return lines;
    }

    public IReadOnlyList<PrintSlice> Slices(double pageHeight)
    {
        var slices = new List<PrintSlice>();
        var begin = 0d;
        foreach (var (line, top) in _lines)
        {
            if (top > begin && top + line.Height - begin > pageHeight)
            {
                slices.Add(new PrintSlice(begin, top - begin));
                begin = top;
            }
        }

        slices.Add(new PrintSlice(begin, Height - begin));
        return slices;
    }

    // ---- Letters ---------------------------------------------------------------------------------------------------

    /// <summary>A text in pieces, each with a typeface that has its letters: the name of a product may be in any script.</summary>
    private List<(string Text, SKTypeface Face)> Runs(string text, bool isStrong)
    {
        var main = isStrong ? _bold : _regular;
        var runs = new List<(string Text, SKTypeface Face)>();
        foreach (var rune in text.EnumerateRunes())
        {
            var face = main.ContainsGlyph(rune.Value) ? main : Other(rune.Value) ?? main;
            if (runs.Count > 0 && runs[^1].Face == face)
            {
                runs[^1] = (runs[^1].Text + rune, face);
            }
            else
            {
                runs.Add((rune.ToString(), face));
            }
        }

        return runs;
    }

    private SKTypeface? Other(int character)
    {
        if (!_others.TryGetValue(character, out var face))
        {
            face = _others[character] = SKFontManager.Default.MatchCharacter(character);
        }

        return face;
    }

    private double Measure(string text, bool isStrong)
    {
        var width = 0d;
        foreach (var (part, face) in Runs(text, isStrong))
        {
            using var font = Font(face, isStrong);
            width += font.MeasureText(face.GetGlyphs(part));
        }

        return width;
    }

    private SKFont Font(SKTypeface face, bool isStrong) => new(face, (float)SizeOf(isStrong)) { Edging = SKFontEdging.Antialias, Subpixel = true };

    // ---- Drawing ---------------------------------------------------------------------------------------------------

    private void Draw(SKCanvas canvas, PrintSlice slice)
    {
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var rule = new SKPaint { Color = SKColors.Black, IsStroke = true, StrokeWidth = 0.7f, PathEffect = SKPathEffect.CreateDash([2.2f, 1.8f], 0) };
        foreach (var (line, top) in _lines)
        {
            if (top < slice.Top - 0.01 || top >= slice.Top + slice.Height - 0.01)
            {
                continue;
            }

            if (line.IsRule)
            {
                var middle = (float)(top + (line.Height / 2));
                canvas.DrawLine(0, middle, (float)Width, middle, rule);
                continue;
            }

            if (line.Code is { } code)
            {
                // whole modules without soft edges: the paper of a receipt printer knows only black and white
                using var module = new SKPaint { Color = SKColors.Black, IsAntialias = false };
                var size = (float)(CodeSize / (code.Size + 8));
                var corner = (float)((Right - CodeSize) / 2);
                for (var y = 0; y < code.Size; y++)
                {
                    for (var x = 0; x < code.Size; x++)
                    {
                        var from = x;
                        while (code[x, y])
                        {
                            x++;
                        }

                        if (x > from)
                        {
                            canvas.DrawRect(SKRect.Create(corner + ((from + 4) * size), (float)top + ((y + 4) * size), (x - from) * size, size), module);
                        }
                    }
                }

                continue;
            }

            foreach (var (text, left) in line.Texts)
            {
                var x = left;
                foreach (var (part, face) in Runs(text, line.IsStrong))
                {
                    using var font = Font(face, line.IsStrong);
                    canvas.DrawText(part, x, (float)(top + SizeOf(line.IsStrong)), font, ink);
                    x += font.MeasureText(face.GetGlyphs(part));
                }
            }
        }
    }

    public PrintRaster Render(PrintSlice slice, double dotsPerInch, int top, int height)
    {
        var scale = (float)(dotsPerInch / 72);
        var info = new SKImageInfo((int)Math.Round(Width * scale), height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(0, -top);
            canvas.Scale(scale);
            canvas.Translate(0, (float)-slice.Top);
            Draw(canvas, slice);
        }

        var pixels = new byte[info.Width * info.Height * 4];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, pixels.Length);
        return new PrintRaster(info.Width, info.Height, pixels);
    }

    public void WritePdf(Stream output, IReadOnlyList<PrintSlice> slices, double pageWidth, double pageHeight, double left, double top)
    {
        using var stream = new SKManagedWStream(output);
        using var document = SKDocument.CreatePdf(stream);
        foreach (var slice in slices)
        {
            var canvas = document.BeginPage((float)pageWidth, (float)pageHeight);
            canvas.Translate((float)left, (float)(top - slice.Top));
            Draw(canvas, slice);
            document.EndPage();
        }

        document.Close();
    }

    /// <summary>The whole receipt as a picture for the screen.</summary>
    public WriteableBitmap ToBitmap(double scale)
    {
        var dpi = 96 * scale;
        var raster = Render(new PrintSlice(0, Height), dpi, 0, Math.Max(1, (int)Math.Ceiling(Height / 72 * dpi)));
        var bitmap = new WriteableBitmap(new PixelSize(raster.Width, raster.Height), new Vector(dpi, dpi), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        for (var row = 0; row < raster.Height; row++)
        {
            Marshal.Copy(raster.Pixels, row * raster.Width * 4, buffer.Address + (row * buffer.RowBytes), raster.Width * 4);
        }

        return bitmap;
    }

    public void Dispose()
    {
        _regular.Dispose();
        _bold.Dispose();
        foreach (var face in _others.Values)
        {
            face?.Dispose();
        }
    }
}

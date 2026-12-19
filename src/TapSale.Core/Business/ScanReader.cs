namespace TapSale.Core.Business;

/// <summary>
/// A barcode scanner is a keyboard that types faster than a person and ends with Enter. This tells the two apart by the time between the keys (TapSale's web till does the
/// same, js/till.js "a scanner"); the window gives it every character and the Enter, whatever has the focus.
/// </summary>
public sealed class ScanReader
{
    /// <summary>The longest pause between two characters of a scanner. A person who types fast needs twice as long.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(60);

    /// <summary>Shorter codes are not taken for one: somebody could have typed them.</summary>
    private const int Shortest = 4;

    private string _code = "";
    private TimeSpan _last;

    /// <summary>Raised before the first character of something that may become a code: the place to remember what its characters are going to change.</summary>
    public event EventHandler? Beginning;

    /// <summary>A text was typed at this moment.</summary>
    public void Type(string? text, TimeSpan now)
    {
        if (string.IsNullOrEmpty(text) || char.IsControl(text[0]))
        {
            return;
        }

        if (_code.Length == 0 || now - _last > Pause)
        {
            _code = "";
            Beginning?.Invoke(this, EventArgs.Empty);
        }

        _code += text;
        _last = now;
    }

    /// <summary>Enter: the code that was scanned, or null when a person pressed it.</summary>
    public string? End(TimeSpan now)
    {
        var code = _code;
        _code = "";
        return code.Length >= Shortest && now - _last <= Pause ? code : null;
    }
}

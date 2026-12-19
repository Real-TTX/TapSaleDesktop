namespace TapSale.Core.Business;

/// <summary>
/// An amount typed key by key (the keypad of the till, the digits of a keyboard): "20" is 20 €, "12,5" is 12,50 €. It only takes keys that keep it an amount of
/// its currency (no comma for yen, three decimals for dinars), so there is never anything to correct.
/// </summary>
public sealed class CashEntry(Currency currency)
{
    public Currency Currency { get; } = currency;

    /// <summary>A currency without decimals has the larger numbers: 10.000.000 Rp is an evening, not a mistake.</summary>
    private int MaxWholeDigits => Currency.Digits == 0 ? 9 : 7;

    /// <summary>What was typed ("12,5"), with the decimal mark of the language; empty: nothing yet.</summary>
    public string Text { get; private set; } = "";

    /// <summary>True after <see cref="Set"/>: the next digit begins a new amount instead of going behind this one.</summary>
    private bool _isSet;

    public event EventHandler? Changed;

    private (string Text, bool IsSet) _kept = ("", false);

    /// <summary>Remembers the amount as it is now, for <see cref="Restore"/>: a scanner that is used while somebody pays types digits too.</summary>
    public void Remember() => _kept = (Text, _isSet);

    public void Restore()
    {
        Change(_kept.Text);
        _isSet = _kept.IsSet;
    }

    public bool IsEmpty => Text.Length == 0;

    /// <summary>The amount in cents; null while nothing is typed.</summary>
    public long? Cents => IsEmpty ? null : Money.TryParse(Text.TrimEnd(Mark) is { Length: > 0 } text ? text : "0", Currency, out var cents) ? cents : null;

    private static char Mark => Infrastructure.CoreLanguage.IsGerman ? ',' : '.';

    /// <summary>A digit, a comma or a point; false when it does not fit (a decimal too many, a second comma).</summary>
    public bool Type(char key)
    {
        var text = _isSet && char.IsAsciiDigit(key) ? "" : Text;
        var mark = text.IndexOf(Mark);
        if (key is ',' or '.')
        {
            if (mark >= 0 || Currency.Digits == 0)
            {
                return false;
            }

            text = text.Length == 0 ? $"0{Mark}" : text + Mark;
        }
        else if (!char.IsAsciiDigit(key) || (mark >= 0 ? text.Length - mark > Currency.Digits : text.TrimStart('0').Length >= MaxWholeDigits))
        {
            return false;
        }
        else
        {
            text = text == "0" ? key.ToString() : text + key;
        }

        Change(text);
        return true;
    }

    /// <summary>Types several keys ("00").</summary>
    public void Type(string keys)
    {
        foreach (var key in keys)
        {
            Type(key);
        }
    }

    public void Backspace()
    {
        if (!IsEmpty)
        {
            Change(_isSet ? "" : Text[..^1]);
        }
    }

    public void Clear() => Change("");

    /// <summary>Puts a whole amount there (a note, "Passend").</summary>
    public void Set(long cents)
    {
        Change(Money.Plain(cents, Currency, Infrastructure.CoreLanguage.Code));
        _isSet = true;
    }

    private void Change(string text)
    {
        _isSet = false;
        if (text != Text)
        {
            Text = text;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using TapSale.Core.Business;

namespace TapSale.Controls;

/// <summary>
/// The till's own keypad with the amount above it: large keys for a finger, and the same keys of a keyboard (<see cref="HandleKey"/>, <see cref="HandleText"/>). The
/// amount is a <see cref="CashEntry"/>; the buttons never take the focus, so Enter always means the button of the dialog.
/// </summary>
internal sealed class Keypad : StackPanel
{
    private const double KeyHeight = 58;

    private readonly TextBlock _amount = new() { FontSize = MatTokens.Type.Fs3xl, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _display;
    private readonly TileGrid _keys = new() { FixedColumns = 3, Spacing = 8 };

    public Keypad(string label, CashEntry entry)
    {
        Entry = entry;
        Spacing = 10;
        var clear = ProductParts.IconButton("x", T("Betrag leeren", "Clear the amount"), null, 18);
        clear.Focusable = false;
        clear.Click += (_, _) => Entry.Clear();
        clear.VerticalAlignment = VerticalAlignment.Center;
        _display = new Border
        {
            Padding = new Thickness(16, 8, 10, 8),
            MinHeight = 62,
            BorderThickness = new Thickness(1),
            Child = new DockPanel { Children = { Ui.Docked(clear, Dock.Right), _amount } },
        }.Use(Border.BackgroundProperty, "Mat.Surface2").Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
        AutomationProperties.SetName(_display, label);
        Children.Add(new TextBlock { Text = label }.Themed("MatText.FieldLabel"));
        Children.Add(_display);

        foreach (var key in new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9" })
        {
            AddKey(key, () => Entry.Type(key));
        }

        var mark = MatLanguage.IsGerman ? "," : ".";
        if (entry.Currency.Digits == 0)
        {
            AddKey("00", () => Entry.Type("00")); // nothing to put behind a comma
        }
        else
        {
            AddKey(mark, () => Entry.Type(mark));
        }

        AddKey("0", () => Entry.Type("0"));
        var back = AddKey("", () => Entry.Backspace());
        back.Content = new MatIcon { Icon = "back", Size = 22, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(back, T("Letzte Ziffer löschen", "Delete the last digit"));
        Children.Add(_keys);

        Placeholder = Formats.Amount(0, entry.Currency);
        Entry.Changed += (_, _) => Refresh();
        Refresh();
    }

    public CashEntry Entry { get; }

    /// <summary>What the field shows while nothing is typed ("0,00 €" faint, or the exact amount).</summary>
    public string Placeholder
    {
        get;
        set
        {
            field = value;
            Refresh();
        }
    } = "";

    /// <summary>The amount as it stands there (tests).</summary>
    public string Shown => _amount.Text ?? "";

    /// <summary>The button of a key ("5", ",") (tests).</summary>
    public Button KeyButton(string key) => _keys.Children.OfType<Button>().First(button => AutomationProperties.GetName(button) == key);

    /// <summary>The keys of a keyboard that are no text: Backspace, Delete.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Back:
                Entry.Backspace();
                return true;
            case Key.Delete:
                Entry.Clear();
                return true;
            default:
                return false;
        }
    }

    /// <summary>The digits, the comma and the point of a keyboard (also those of its number block).</summary>
    public bool HandleText(string? text)
    {
        if (text is not { Length: 1 } || (!char.IsAsciiDigit(text[0]) && text[0] is not (',' or '.')))
        {
            return false;
        }

        Entry.Type(text);
        return true;
    }

    private Button AddKey(string text, Action press)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = text, FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
            Height = KeyHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Focusable = false,
        };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => press();
        _keys.Children.Add(button);
        return button;
    }

    private void Refresh()
    {
        _amount.Text = Entry.IsEmpty ? Placeholder : Formats.Typed(Entry.Text, Entry.Currency);
        _amount.Use(TextBlock.ForegroundProperty, Entry.IsEmpty ? "Mat.TextFaint" : "Mat.Text");
    }
}

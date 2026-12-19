using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using TapSale.Core.Business;

namespace TapSale.Controls;

/// <summary>The colour of a product or category: the colours of <see cref="ProductColors"/> as round buttons, and one that another app chose.</summary>
internal sealed class ColorChoice : WrapPanel
{
    private readonly List<(string Hex, Button Button)> _buttons = [];
    private string _selected = Limits.DefaultColor;

    public ColorChoice()
    {
        ItemSpacing = 4;
        LineSpacing = 4;
        AutomationProperties.SetName(this, T("Farbe", "Color"));
        foreach (var color in ProductColors.All)
        {
            Add(color.Hex, color.Name);
        }

        Select(_selected);
    }

    public event EventHandler? Changed;

    public string Selected
    {
        get => _selected;
        set => Select(Limits.IsColor(value) ? value.ToUpperInvariant() : Limits.DefaultColor);
    }

    internal Button ButtonOf(string hex) => _buttons.First(entry => entry.Hex == hex).Button;

    private void Select(string hex)
    {
        if (_buttons.All(entry => entry.Hex != hex))
        {
            Add(hex, hex);
        }

        _selected = hex;
        foreach (var (each, button) in _buttons)
        {
            ((Panel)button.Content!).Children[1].IsVisible = each == hex;
            button.Use(Button.BorderBrushProperty, each == hex ? "Mat.Accent" : "Mat.Surface");
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Add(string hex, string name)
    {
        var check = new MatIcon { Icon = "check", Size = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.OnAccent");
        var button = new Button
        {
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(2),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Content = new Panel { Width = 28, Height = 28, Children = { ProductParts.Dot(hex, 28), check } },
        };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) => Select(hex);
        _buttons.Add((hex, button));
        Children.Add(button);
    }
}

/// <summary>The icon of a product or category: the set every app of TapSale has (<see cref="ProductIcons"/>).</summary>
internal sealed class IconChoice : WrapPanel
{
    private readonly List<(string Key, Button Button)> _buttons = [];
    private string _selected = ProductIcons.Default;

    public IconChoice()
    {
        ItemSpacing = 6;
        LineSpacing = 6;
        AutomationProperties.SetName(this, T("Symbol", "Icon"));
        foreach (var icon in ProductIcons.All)
        {
            var button = new Button
            {
                Width = 48,
                Height = 48,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = ProductParts.Symbol(icon.Key, 22),
            };
            AutomationProperties.SetName(button, icon.Name(MatLanguage.Code));
            ToolTip.SetTip(button, icon.Name(MatLanguage.Code));
            button.Click += (_, _) => Selected = icon.Key;
            _buttons.Add((icon.Key, button));
            Children.Add(button);
        }

        Selected = _selected;
    }

    public event EventHandler? Changed;

    public string Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            foreach (var (key, button) in _buttons)
            {
                var isChosen = key == (ProductIcons.Contains(value) ? value : ProductIcons.Default);
                button.Use(Button.BackgroundProperty, isChosen ? "Mat.AccentSoft" : "Mat.Surface");
                button.Use(Button.BorderBrushProperty, isChosen ? "Mat.Accent" : "Mat.Border");
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    internal Button ButtonOf(string key) => _buttons.First(entry => entry.Key == key).Button;
}

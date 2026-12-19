using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace TapSale.Controls;

public enum InfoSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// A message in a tinted box with an icon (results, hints, errors without a field), like MatUi's alert (mat-alert): the
/// tint of the state behind it, the icon in the text colour of the state, the message in the text colour. Hidden until shown.
/// </summary>
public sealed class InfoBar : Border
{
    private readonly MatIcon _icon = new() { Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) };
    private readonly SelectableTextBlock _text = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _action = new() { IsVisible = false, Margin = new Thickness(12, -4, -6, -4), VerticalAlignment = VerticalAlignment.Center };
    private Action? _run;

    public InfoBar()
    {
        IsVisible = false;
        this.Use(CornerRadiusProperty, "Mat.Radius");
        Padding = new Thickness(MatTokens.Size.Space4, MatTokens.Size.Space3);
        Margin = new Thickness(0, 0, 0, 12);
        _text.Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        var dock = new DockPanel();
        DockPanel.SetDock(_icon, Dock.Left);
        DockPanel.SetDock(_action, Dock.Right);
        _action.Click += (_, _) => _run?.Invoke();
        dock.Children.Add(_icon);
        dock.Children.Add(_action);
        dock.Children.Add(_text);
        Child = dock;
    }

    /// <summary>The message shown (tests).</summary>
    public string? Text => _text.Text;

    /// <summary>What can be done about it, at the right of the message; null when nothing is offered.</summary>
    internal Button? Action => _action.IsVisible ? _action : null;

    /// <summary>A message with a button.</summary>
    public void Show(string message, InfoSeverity severity, string action, Action run)
    {
        Show(message, severity);
        _action.Content = action;
        _action.IsVisible = true;
        _run = run;
    }

    public void Show(string message, InfoSeverity severity)
    {
        _action.IsVisible = false;
        _run = null;
        var (state, icon) = severity switch
        {
            InfoSeverity.Success => ("Success", "check-circle"),
            InfoSeverity.Warning => ("Warning", "alert"),
            InfoSeverity.Error => ("Danger", "x-circle"),
            _ => ("Info", "info"),
        };
        this.Use(BackgroundProperty, $"Mat.{state}Bg");
        _icon.Use(MatIcon.ForegroundProperty, $"Mat.{state}Text");
        _icon.Icon = icon;
        _text.Text = message;
        IsVisible = true;
    }

    public void Hide() => IsVisible = false;
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using MatDesktop;

namespace TapSale.Controls;

/// <summary>
/// A page with a dialog of its own above it (the payment, the shift): inside the window, so that it also works in full screen and for a finger. Esc and a click
/// beside the dialog close it; the focus goes into it and comes back.
/// </summary>
internal sealed class OverlayHost : Panel
{
    private readonly Border _dim = new() { IsVisible = false };
    private IInputElement? _focusBefore;

    public OverlayHost(Control page)
    {
        Page = page;
        _dim.Use(Border.BackgroundProperty, "Mat.Overlay");
        _dim.PointerPressed += (_, e) =>
        {
            if (e.Source != _dim)
            {
                return;
            }

            if (Dialog is OverlayDialog dialog)
            {
                dialog.RequestClose(); // the page decides: a sale that is being signed is not left
            }
            else
            {
                Close();
            }
        };
        Children.Add(page);
        Children.Add(_dim);
    }

    public Control Page { get; }

    /// <summary>The dialog that is open; null: none.</summary>
    public Control? Dialog => _dim.Child;

    public bool IsOpen => _dim.IsVisible;

    public event EventHandler? Closed;

    public void Show(Control dialog)
    {
        _focusBefore ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        dialog.HorizontalAlignment = HorizontalAlignment.Center;
        dialog.VerticalAlignment = VerticalAlignment.Center;
        dialog.Margin = new Thickness(16);
        dialog.Focusable = true;
        _dim.Child = dialog;
        _dim.IsVisible = true;
        Page.IsEnabled = false;
        Dispatcher.UIThread.Post(() => dialog.Focus(), DispatcherPriority.Loaded);
    }

    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        _dim.IsVisible = false;
        _dim.Child = null;
        Page.IsEnabled = true;
        _focusBefore?.Focus();
        _focusBefore = null;
        Closed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>A dialog of <see cref="OverlayHost"/>: a card with a title, a close button and its content; the keys of a keyboard reach <see cref="HandleKey"/>.</summary>
internal abstract class OverlayDialog : Border
{
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };

    protected OverlayDialog(string title)
    {
        this.Themed("MatCard");
        this.Use(BackgroundProperty, "Mat.Surface");
        this.Use(CornerRadiusProperty, "Mat.RadiusXl");
        Padding = new Thickness(24, 18, 24, 22);
        FocusAdorner = null;
        Avalonia.Automation.AutomationProperties.SetName(this, title);
        var close = ProductParts.IconButton("x", T("Schließen", "Close"), "Esc", 18);
        close.Focusable = false;
        close.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        Child = new DockPanel
        {
            Children =
            {
                Ui.Docked(new DockPanel
                {
                    Margin = new Thickness(0, 0, 0, 14),
                    Children = { Ui.Docked(close, Dock.Right), new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }.Themed("MatText.PageTitle") },
                }, Dock.Top),
                _body,
            },
        };
    }

    /// <summary>The close button, or "Zurück".</summary>
    public event EventHandler? CloseRequested;

    protected Control? Body
    {
        set => _body.Content = value;
    }

    /// <summary>A key of the keyboard while the dialog is open; true when it was taken.</summary>
    public virtual bool HandleKey(KeyEventArgs e) => false;

    /// <summary>A character typed while no field has the focus; true when it was taken.</summary>
    public virtual bool HandleText(string? text) => false;

    /// <summary>A scanner begins to type: the dialog remembers its amount, which <see cref="ForgetScan"/> puts back – the digits of a code are no money.</summary>
    public virtual void BeginScan()
    {
    }

    public virtual void ForgetScan()
    {
    }

    internal void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);
}

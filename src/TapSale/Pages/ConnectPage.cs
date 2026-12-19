using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Models;

namespace TapSale.Pages;

/// <summary>
/// Where the sale lists live: "Dieser Computer" (one click), MatCloud or a server (sign-in in the browser with a code). The first thing a new TapSale shows, and
/// later "Verbindung hinzufügen" and "Neu anmelden" of the settings.
/// </summary>
internal sealed class ConnectPage : UserControl
{
    private readonly PageFrame _frame = new("");
    private readonly FormFields _fields = new();
    private readonly Grid _cards = new() { ColumnDefinitions = new ColumnDefinitions("*,16,*,16,*") };
    private readonly StackPanel _signInPart = new() { IsVisible = false, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 24, 0, 0) };
    private readonly TextBlock _signInTitle = new TextBlock { Margin = new Thickness(0, 0, 0, 10) }.Themed("MatText.SectionTitle");
    private readonly TextBox _address = new();
    private readonly MatFormField _addressField;
    private readonly Button _signIn = Ui.Button("globe", T("Im Browser anmelden", "Sign in in the browser"), "MatButton.Primary");
    private readonly Border _codeCard = new() { IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };
    private readonly SelectableTextBlock _code = new() { FontSize = MatTokens.Type.Fs3xl, FontWeight = FontWeight.SemiBold, LetterSpacing = 3 };
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _local;
    private readonly Button _cloud;
    private readonly Button _server;
    private ConnectionKind _kind = ConnectionKind.MatCloud;
    private CancellationTokenSource? _signingIn;
    private string _verificationUrl = "";

    public ConnectPage()
    {
        _local = Card(ConnectionKind.Local, T("Dieser Computer", "This computer"), T("Ohne Konto, sofort loslegen. Die Listen bleiben auf diesem Computer und können später umziehen.", "No account, start right away. The lists stay on this computer and can move later."));
        _cloud = Card(ConnectionKind.MatCloud, "MatCloud", T("Deine Listen auf allen Geräten, mit anderen geteilt. Mit deinem MatCloud-Konto.", "Your lists on all devices, shared with others. With your MatCloud account."));
        _server = Card(ConnectionKind.Server, T("Server", "Server"), T("Ein eigener TapSale-Server, zum Beispiel vom Verein. Du brauchst seine Adresse und ein Konto.", "A TapSale server of your own, for example the club’s. You need its address and an account."));
        _local.Click += (_, _) => UseThisComputer();
        _cloud.Click += (_, _) => Choose(ConnectionKind.MatCloud);
        _server.Click += (_, _) => Choose(ConnectionKind.Server);
        _cards.Children.Add(_local);
        _cards.Children.Add(Ui.Cell(_cloud, 0, 2));
        _cards.Children.Add(Ui.Cell(_server, 0, 4));

        AutomationProperties.SetName(_address, T("Adresse", "Address"));
        AutomationProperties.SetName(_code, T("Code für die Anmeldung", "Sign-in code"));
        _addressField = _fields.Add(nameof(Connection.ServerUrl), T("Adresse", "Address"), _address);
        _address.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                await SignInAsync();
            }
        };
        _signIn.Click += async (_, _) => await SignInAsync();
        _code.Use(SelectableTextBlock.ForegroundProperty, "Mat.AccentText");
        _code.Use(SelectableTextBlock.FontFamilyProperty, "Mat.Mono");
        var again = Ui.Button("external", T("Seite erneut öffnen", "Open the page again"));
        again.Click += (_, _) => Ui.OpenExternal(_verificationUrl);
        var cancel = Ui.Button("x", T("Abbrechen", "Cancel"));
        cancel.Click += (_, _) => _signingIn?.Cancel();
        CancelButton = cancel;
        _codeCard.Child = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Text(T("Dein Code", "Your code"), "MatText.Muted"), _code,
                new TextBlock { Text = T("Melde dich auf der geöffneten Seite an und bestätige dort denselben Code. TapSale verbindet sich dann von selbst.", "Sign in on the page that opened and confirm the same code there. TapSale then connects by itself."), TextWrapping = TextWrapping.Wrap },
                new ActionBar { Children = { again, cancel } },
            },
        };
        _codeCard.Themed("MatCard");
        _signInPart.Children.Add(_signInTitle);
        _signInPart.Children.Add(_addressField);
        _signInPart.Children.Add(_signIn);
        _signInPart.Children.Add(_codeCard);
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _frame.Body = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star) { MaxWidth = 980 }], Margin = new Thickness(0, 4, 14, 14), Children = { new StackPanel { Children = { _cards, _signInPart } } } } };
        _frame.SetFooter(new ActionBar { Children = { _back } });
        Content = _frame;
        _signIn.HorizontalAlignment = HorizontalAlignment.Left;
        DetachedFromVisualTree += (_, _) => _signingIn?.Cancel();
    }

    /// <summary>Called with the connection that was made or signed in again.</summary>
    public Action<Connection>? Connected { get; set; }

    internal Button LocalCard => _local;

    internal Button CloudCard => _cloud;

    internal Button ServerCard => _server;

    internal TextBox AddressBox => _address;

    internal Button SignInButton => _signIn;

    internal Button CancelButton { get; }

    internal string CodeText => _code.Text ?? "";

    internal bool IsWaiting => _codeCard.IsVisible;

    internal InfoBar Message => _frame.Message;

    internal FormFields Fields => _fields;

    public static string IconOf(ConnectionKind kind) => kind switch { ConnectionKind.MatCloud => "cloud", ConnectionKind.Server => "server", _ => "monitor" };

    /// <param name="isFirst">The first start: a welcome instead of "Verbindung hinzufügen", and nothing to go back to.</param>
    /// <param name="note">Why the page was opened (a list is to be transferred), or null.</param>
    /// <param name="again">The connection to sign in again, or null.</param>
    public void Load(bool isFirst, string? note = null, Connection? again = null)
    {
        _signingIn?.Cancel();
        _fields.Clear();
        _frame.Message.Hide();
        _codeCard.IsVisible = false;
        _frame.TitleText.Text = again is not null ? T("Neu anmelden", "Sign in again") : isFirst ? T("Willkommen bei TapSale", "Welcome to TapSale") : T("Verbindung hinzufügen", "Add a connection");
        _frame.Subtitle = again is not null
            ? F("{0}, Konto {1}. Was noch nicht übertragen ist, wird nach der Anmeldung gesendet.", "{0}, account {1}. What is not transferred yet is sent after the sign-in.", ConnectionService.NameOf(again), again.PersonName)
            : isFirst ? T("Die Kasse für Vereine und Veranstaltungen. Wo sollen deine Verkaufslisten liegen? Du kannst später weitere Orte hinzufügen.", "The till for clubs and events. Where should your sale lists live? You can add more places later.")
            : T("Wo sollen Verkaufslisten liegen? Mehrere Orte zugleich sind möglich.", "Where should sale lists live? Several places at once are possible.");
        _back.IsVisible = !isFirst;
        _cards.IsVisible = again is null;
        _local.IsEnabled = !AccessPolicy.IsConfigurationLocked && ConnectionService.List().All(connection => !connection.IsLocal);
        _cloud.IsEnabled = !AccessPolicy.IsConfigurationLocked && AccessPolicy.IsConnectionAllowed(ConnectionKind.MatCloud);
        _server.IsEnabled = !AccessPolicy.IsConfigurationLocked && AccessPolicy.IsConnectionAllowed(ConnectionKind.Server);
        _signInPart.IsVisible = false;
        Mark(null);
        if (note is not null)
        {
            _frame.Message.Show(note, InfoSeverity.Info);
        }

        if (again is not null)
        {
            Choose(again.Kind);
            _address.Text = again.ServerUrl;
            _address.IsEnabled = false;
        }
    }

    /// <summary>"Dieser Computer": one click.</summary>
    private void UseThisComputer()
    {
        try
        {
            Connected?.Invoke(ConnectionService.AddLocal());
        }
        catch (BusinessException exception)
        {
            _frame.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private void Choose(ConnectionKind kind)
    {
        _signingIn?.Cancel();
        _kind = kind;
        _fields.Clear();
        Mark(kind);
        _signInPart.IsVisible = true;
        _address.IsEnabled = true;
        _signInTitle.Text = kind == ConnectionKind.MatCloud ? T("Mit MatCloud verbinden", "Connect to MatCloud") : T("Server verbinden", "Connect a server");
        _address.Text = kind == ConnectionKind.MatCloud ? Connection.DefaultCloudUrl : "";
        _address.Watermark = kind == ConnectionKind.MatCloud ? Connection.DefaultCloudUrl : "https://kasse.example.com";
        _addressField.Hint = kind == ConnectionKind.MatCloud
            ? T("Nur ändern, wenn deine MatCloud eine andere Adresse hat.", "Change it only if your MatCloud has another address.")
            : T("Die Adresse, unter der du TapSale im Browser öffnest. Im eigenen Netz oft mit http://, z. B. http://192.168.0.10:9262.", "The address you open TapSale at in the browser. In a network of your own often with http://, e.g. http://192.168.0.10:9262.");
        Avalonia.Threading.Dispatcher.UIThread.Post(() => (kind == ConnectionKind.MatCloud ? (Control)_signIn : _address).Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The waiting code as a picture shows it: no host is asked.</summary>
    internal void ShowCodeForSnapshot(ConnectionKind kind, string code)
    {
        Choose(kind);
        _code.Text = code;
        _codeCard.IsVisible = true;
        _signIn.IsVisible = _address.IsEnabled = false;
    }

    private void Mark(ConnectionKind? kind)
    {
        _cloud.Use(BorderBrushProperty, kind == ConnectionKind.MatCloud ? "Mat.Accent" : "Mat.Border");
        _server.Use(BorderBrushProperty, kind == ConnectionKind.Server ? "Mat.Accent" : "Mat.Border");
        _cloud.Use(BackgroundProperty, kind == ConnectionKind.MatCloud ? "Mat.AccentSoft" : "Mat.Surface");
        _server.Use(BackgroundProperty, kind == ConnectionKind.Server ? "Mat.AccentSoft" : "Mat.Surface");
    }

    private async Task SignInAsync()
    {
        if (_signingIn is not null)
        {
            return;
        }

        _fields.Clear();
        _frame.Message.Hide();
        var signingIn = _signingIn = new CancellationTokenSource();
        var isAddressFixed = !_address.IsEnabled;
        _signIn.IsEnabled = _address.IsEnabled = false;
        try
        {
            var pending = await ConnectionService.StartSignInAsync(_kind, _address.Text, signingIn.Token);
            _verificationUrl = pending.VerificationUrl;
            _code.Text = pending.UserCode;
            _codeCard.IsVisible = true;
            _signIn.IsVisible = false;
            Ui.OpenExternal(pending.VerificationUrl);
            var connection = await ConnectionService.CompleteSignInAsync(pending, signingIn.Token);
            Connected?.Invoke(connection);
        }
        catch (OperationCanceledException)
        {
            _frame.Message.Show(T("Die Anmeldung wurde abgebrochen.", "The sign-in was cancelled."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            signingIn.Dispose();
            _signingIn = null;
            _codeCard.IsVisible = false;
            _signIn.IsVisible = _signIn.IsEnabled = true;
            _address.IsEnabled = !isAddressFixed;
        }
    }

    private static Button Card(ConnectionKind kind, string title, string text)
    {
        var tile = Ui.IconTile(IconOf(kind), 48, 24);
        tile.HorizontalAlignment = HorizontalAlignment.Left;
        var button = new Button
        {
            Height = 190,
            Padding = new Thickness(20, 18),
            CornerRadius = new CornerRadius(MatTokens.Size.RadiusXl),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    tile,
                    new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 4, 0, 0) },
                    new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.Normal }.Themed("MatText.Muted"),
                },
            },
        }.Use(Button.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(button, title);
        return button;
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Core.Printing;
using TapSale.Dialogs;

namespace TapSale.Pages;

/// <summary>
/// The settings of this computer in tabs. Every change goes through the business layer (SettingsService, AutostartService, ConnectionService, UpdateService),
/// which checks values and policies; an error is shown at its field or above the tabs. A configuration locked by the organisation
/// (<see cref="AccessPolicy.IsConfigurationLocked"/>) is shown read-only.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string TillTab = "till";
    public const string ReceiptsTab = "receipts";
    public const string ConnectionsTab = "connections";
    public const string UpdatesTab = "updates";
    public const string AdvancedTab = "advanced";

    private bool _isLoading;
    private bool _connectionsPosted;
    private UpdateManifest? _availableUpdate;
    private List<string> _printers = [];
    private string? _default;

    public SettingsPage()
    {
        InitializeComponent();
        TrayRow.Title = TrayBehavior.Title;
        TrayRow.Description = TrayBehavior.Description;
        AutomationProperties.SetName(TraySwitch, TrayBehavior.Title);
        AutostartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            if (AutostartSwitch.IsChecked == true)
            {
                AutostartService.Enable(App.ExecutablePath);
            }
            else
            {
                AutostartService.Disable();
            }
        });
        TraySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MinimizeToTray = TraySwitch.IsChecked == true }));
        ThemeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) }));
        LanguageRow.LanguageChanged += (_, language) => Apply(() => SettingsService.Update(settings => settings with { Language = language }));
        LanguageRow.RestartRequested += (_, _) => App.Instance.Restart();
        TillViewChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { TillView = (TillView)Math.Max(0, TillViewChoice.SelectedIndex) }));
        ConfirmResetSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ConfirmReset = ConfirmResetSwitch.IsChecked == true }));
        ShowLastChangeSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ShowLastChange = ShowLastChangeSwitch.IsChecked == true }));
        FullScreenSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { StartInFullScreen = FullScreenSwitch.IsChecked == true }));
        PrinterChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Printer = PrinterChoice.SelectedIndex > 0 ? _printers[PrinterChoice.SelectedIndex - 1] : "" }));
        PaperChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Paper = (ReceiptPaper)Math.Max(0, PaperChoice.SelectedIndex) }));
        ShowEverySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ShowEveryReceipt = ShowEverySwitch.IsChecked == true }));
        PrintEverySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { PrintEveryReceipt = PrintEverySwitch.IsChecked == true }));
        CheckUpdatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { CheckForUpdates = CheckUpdatesSwitch.IsChecked == true }));
        AutoInstallSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = AutoInstallSwitch.IsChecked == true }));
        PolicyHelpText.Text = T(@"Administratoren können TapSale per Richtlinie einschränken (LockConfiguration, DisableCloud, DisableServer, DisableUpdates, DisableDelete) – unter Windows in HKLM\SOFTWARE\Policies\TapSale, unter macOS per Konfigurationsprofil info.schmoldt.tapsale.desktop.",
            @"Administrators can restrict TapSale by policy (LockConfiguration, DisableCloud, DisableServer, DisableUpdates, DisableDelete) – on Windows in HKLM\SOFTWARE\Policies\TapSale, on macOS with the configuration profile info.schmoldt.tapsale.desktop.");
        foreach (var (keys, what) in TillKeys())
        {
            KeysPanel.Children.Add(KeyRow(keys, what));
        }

        UpdateCoordinator.Checked += (_, result) => ShowUpdateResult(result);
        Ui.WhileShown(this, Subscribe, Unsubscribe, () =>
        {
            Load();
            _ = LoadPrintersAsync();
        });
        Load();
    }

    /// <summary>The keys of the till with what they do – the one list of them in the app (README.md has the same).</summary>
    internal static IReadOnlyList<(string[] Keys, string What)> TillKeys()
    {
        var command = Ui.CommandKey.Name;
        return
        [
            (["F2"], T("Kassieren", "Take payment")),
            ([T("Eingabe", "Enter")], T("Im Bezahlen: abschließen. Ohne Betrag heißt es „Passend“.", "In the payment: complete. Without an amount it means exact cash.")),
            (["0 … 9", MatLanguage.IsGerman ? "," : "."], T("Im Bezahlen: der gegebene Betrag", "In the payment: the cash given")),
            (["F3", $"{command}+F"], T("Produkt suchen; du kannst auch einfach lostippen", "Search a product; you can also just start typing")),
            (["+", "−"], T("Eins mehr oder weniger vom zuletzt gewählten Produkt", "One more or less of the product chosen last")),
            ([$"{command}+{T("Entf", "Del")}"], T("Bestellung zurücksetzen", "Reset the order")),
            ([$"{command}+P"], T("Beleg des letzten Verkaufs drucken", "Print the receipt of the last sale")),
            ([T("Scanner", "Scanner")], T("Ein gescannter Barcode legt sein Produkt in die Bestellung", "A scanned barcode puts its product into the order")),
            (["F4"], T("Schicht öffnen oder schließen", "Open or close the shift")),
            (OperatingSystem.IsMacOS() ? ["⌃⌘F", "F11"] : ["F11"], T("Vollbild ein und aus", "Full screen on and off")),
            (["Esc"], T("Zurück, Dialog schließen", "Back, close a dialog")),
            ([$"{command}+1 … 5"], T("Kasse, Verkäufe, Auswertung, Verkaufslisten, Kassenschicht", "Till, sales, report, sale lists, cash shift")),
            ([$"{command}+L"], T("Verkaufsliste wechseln", "Switch the sale list")),
            (["F5"], T("Jetzt abgleichen", "Sync now")),
        ];
    }

    /// <summary>The tab shown (tests).</summary>
    internal string CurrentTab => Tabs.SelectedItem switch
    {
        var item when item == TillTabItem => TillTab,
        var item when item == ReceiptsTabItem => ReceiptsTab,
        var item when item == ConnectionsTabItem => ConnectionsTab,
        var item when item == UpdatesTabItem => UpdatesTab,
        var item when item == AdvancedTabItem => AdvancedTab,
        _ => GeneralTab,
    };

    public void SelectTab(string tab) => Tabs.SelectedItem = tab switch
    {
        TillTab => TillTabItem,
        ReceiptsTab => ReceiptsTabItem,
        ConnectionsTab => ConnectionsTabItem,
        UpdatesTab => UpdatesTabItem,
        AdvancedTab => AdvancedTabItem,
        _ => GeneralTabItem,
    };

    private void Subscribe()
    {
        SettingsService.Changed += OnSettingsChanged;
        DataEvents.Changed += OnDataChanged;
        SyncService.StatusChanged += OnStatusChanged;
    }

    private void Unsubscribe()
    {
        SettingsService.Changed -= OnSettingsChanged;
        DataEvents.Changed -= OnDataChanged;
        SyncService.StatusChanged -= OnStatusChanged;
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(Load);

    private void OnDataChanged(object? sender, DataChange change) => PostConnections();

    private void OnStatusChanged(object? sender, ConnectionStatus status) => PostConnections();

    private void PostConnections()
    {
        if (_connectionsPosted)
        {
            return;
        }

        _connectionsPosted = true;
        Ui.Post(() =>
        {
            _connectionsPosted = false;
            ShowConnections();
        });
    }

    /// <summary>Shows the stored settings (again after every change, also from the tray or the till).</summary>
    private void Load()
    {
        _isLoading = true;
        try
        {
            var settings = SettingsService.Get();
            var locked = AccessPolicy.IsConfigurationLocked;
            if (locked)
            {
                PolicyNote.Show(T("Von deiner Organisation festgelegt: die Einstellungen sind gesperrt (Richtlinie LockConfiguration). Du kannst sie ansehen, aber nicht ändern.",
                    "Set by your organization: the settings are locked (policy LockConfiguration). You can view them but not change them."), InfoSeverity.Info);
            }
            else if (AccessPolicy.IsCloudDisabled || AccessPolicy.IsServerDisabled || AccessPolicy.AreUpdatesDisabled || AccessPolicy.IsDeleteDisabled)
            {
                PolicyNote.Show(T("Von deiner Organisation festgelegt: was eine Richtlinie bestimmt, ist hier ausgeschaltet.", "Set by your organization: what a policy decides is turned off here."), InfoSeverity.Info);
            }
            else
            {
                PolicyNote.Hide();
            }

            AutostartSwitch.IsChecked = AutostartService.IsEnabled();
            AutostartSwitch.IsEnabled = AutostartService.IsSupported && !locked;
            TraySwitch.IsChecked = settings.MinimizeToTray;
            ThemeChoice.SelectedIndex = (int)settings.Theme;
            LanguageRow.Show(settings.Language);
            if (!DeviceNameBox.IsFocused)
            {
                DeviceNameBox.Text = settings.DeviceName;
            }

            DeviceNameBox.Watermark = AppInfo.MachineName;
            TillViewChoice.SelectedIndex = (int)settings.TillView;
            ConfirmResetSwitch.IsChecked = settings.ConfirmReset;
            ShowLastChangeSwitch.IsChecked = settings.ShowLastChange;
            FullScreenSwitch.IsChecked = settings.StartInFullScreen;
            ShowPrinters(settings.Printer);
            PaperChoice.SelectedIndex = (int)settings.Paper;
            ShowEverySwitch.IsChecked = settings.ShowEveryReceipt ?? ListService.List(withArchived: false).Any(list => list.IsFiscal);
            PrintEverySwitch.IsChecked = settings.PrintEveryReceipt;
            CheckUpdatesSwitch.IsChecked = settings.CheckForUpdates;
            AutoInstallSwitch.IsChecked = settings.InstallUpdatesAutomatically;
            foreach (var control in new Control[]
                     {
                         ThemeChoice, LanguageRow, TraySwitch, DeviceNameBox, DeviceNameButton, TillViewChoice, ConfirmResetSwitch, ShowLastChangeSwitch, FullScreenSwitch, PrinterChoice, PaperChoice, PrintEverySwitch, ResetButton, AddConnectionButton,
                     })
            {
                control.IsEnabled = !locked;
            }

            InstalledVersionText.Text = MatVersion.Value(AppInfo.Version, AppInfo.Channel);
            ChannelText.Text = AppInfo.Channel switch
            {
                "release" => T("Release (Branch main)", "Release (branch main)"),
                "nightly" => T("Nightly (Branch dev)", "Nightly (branch dev)"),
                _ => T("Lokaler Build – keine Updates", "Local build – no updates"),
            };
            LastCheckText.Text = Formats.When(UpdateService.LastCheck);
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = UpdateService.CanUpdate && !locked;
            LauncherManagedCard.IsVisible = LauncherLink.IsManaged;

            DataFolderRow.Description = AppPaths.DataDirectory;
            ShowConnections();
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>The printers are asked for on another thread: one in a network that is gone takes its time.</summary>
    private async Task LoadPrintersAsync()
    {
        var printers = await Task.Run(PrintService.Printers);
        _default = printers.FirstOrDefault(printer => printer.IsDefault)?.Name;
        _printers = [.. printers.Select(printer => printer.Name)];
        Load();
    }

    /// <summary>The default printer first, then every printer; one that was chosen and is gone stays there, so that nothing else prints unasked.</summary>
    private void ShowPrinters(string chosen)
    {
        if (chosen.Length > 0 && !_printers.Contains(chosen))
        {
            _printers = [.. _printers, chosen];
        }

        PrinterChoice.ItemsSource = new[] { _default is null ? T("Standarddrucker", "Default printer") : F("Standarddrucker ({0})", "Default printer ({0})", _default) }.Concat(_printers).ToList();
        PrinterChoice.SelectedIndex = chosen.Length == 0 ? 0 : _printers.IndexOf(chosen) + 1;
    }

    private async void OnTestPrintClick(object? sender, RoutedEventArgs e)
    {
        var printer = "";
        if (await PageActions.RunAsync(PageMessage, async () => printer = await PrintService.PrintTestAsync()))
        {
            PageMessage.Show(F("Der Probedruck ist beim Drucker „{0}“.", "The test print is at the printer “{0}”.", printer), InfoSeverity.Success);
        }
    }

    private void Apply(Action change)
    {
        if (_isLoading)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            PageMessage.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message, exception.Field);
            Load();
        }
    }

    /// <summary>Says above the tabs what the window did meanwhile (a form that was closed, a change that failed).</summary>
    internal void ShowMessage(string message, InfoSeverity severity)
    {
        PageMessage.Show(message, severity);
        PageMessage.BringIntoView();
    }

    private void ShowError(string message, string? field)
    {
        if (!FormErrors.ShowError(this, field, message))
        {
            PageMessage.Show(message, InfoSeverity.Error);
        }
    }

    // ---- Till --------------------------------------------------------------------------------------------------------

    private void OnDeviceNameClick(object? sender, RoutedEventArgs e) => Apply(() =>
    {
        SettingsService.Update(settings => settings with { DeviceName = DeviceNameBox.Text ?? "" });
        PageMessage.Show(F("Diese Kasse heißt jetzt „{0}“.", "This till is called “{0}” now.", SettingsService.DeviceName), InfoSeverity.Success);
    });

    private static Control KeyRow(string[] keys, string what)
    {
        var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Width = 170 };
        foreach (var key in keys)
        {
            caps.Children.Add(new Border { Child = new TextBlock { Text = key } }.Themed("MatKeyCap"));
        }

        return new DockPanel { Children = { Ui.Docked(caps, Dock.Left), new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center } } };
    }

    // ---- Connections -------------------------------------------------------------------------------------------------

    /// <summary>The cards of the connections (tests look for a button by its name).</summary>
    internal Panel ConnectionCards => ConnectionsPanel;

    private void ShowConnections()
    {
        // a person is writing a name: the cards wait until they are done
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox { Tag: Guid })
        {
            return;
        }

        ConnectionsPanel.Children.Clear();
        foreach (var connection in ConnectionService.List())
        {
            ConnectionsPanel.Children.Add(ConnectionCard(connection));
        }

        if (ConnectionsPanel.Children.Count == 0)
        {
            ConnectionsPanel.Children.Add(new TextBlock { Text = T("Noch keine Verbindung.", "No connection yet.") }.Themed("MatText.Muted"));
        }
    }

    private Control ConnectionCard(Connection connection)
    {
        var status = SyncService.StatusOf(connection);
        var name = ConnectionService.NameOf(connection);
        var locked = AccessPolicy.IsConfigurationLocked;
        var actions = new ActionBar { Margin = new Thickness(0, 14, 0, 0) };
        Button Add(string icon, string text, Action run, string? theme = null)
        {
            var button = Ui.Button(icon, text, theme);
            AutomationProperties.SetName(button, $"{text}: {name}");
            button.Click += (_, _) => run();
            actions.Children.Add(button);
            return button;
        }

        var lists = ListService.List().Count(entry => entry.Connection.Id == connection.Id);
        var text = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = name, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = connection.IsLocal ? ListCount(lists) : $"{Account(connection)} · {ListCount(lists)}",
                    TextWrapping = TextWrapping.Wrap,
                }.Themed("MatText.Muted"),
                new MatStateDot { State = StateOf(status), Margin = new Thickness(0, 4, 0, 0) },
            },
        };
        if (status is { State: ConnectionState.Online, LastSync: { } last })
        {
            ToolTip.SetTip(text, F("Zuletzt abgeglichen: {0}", "Last sync: {0}", Formats.When(last)));
        }

        if (connection.IsLocal)
        {
            var person = new TextBox { Text = connection.PersonName, Width = 240, MaxLength = 80, Tag = connection.Id };
            AutomationProperties.SetName(person, T("Dein Name an den Verkäufen", "Your name on the sales"));
            void Rename() => Apply(() =>
            {
                ConnectionService.RenamePerson(connection.Id, person.Text ?? "");
                PageMessage.Show(T("Der Name ist gespeichert. Er steht ab jetzt an den Verkäufen.", "The name is saved. From now on it appears on the sales."), InfoSeverity.Success);
            });
            var apply = Ui.Button("check", T("Übernehmen", "Apply"));
            apply.Click += (_, _) => Rename();
            person.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter)
                {
                    e.Handled = true;
                    Rename();
                }
            };
            person.IsEnabled = apply.IsEnabled = !locked;
            text.Children.Add(new StackPanel
            {
                Margin = new Thickness(0, 12, 0, 0),
                Spacing = 6,
                Children = { new TextBlock { Text = T("Dein Name an den Verkäufen", "Your name on the sales") }.Themed("MatText.FieldLabel"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { person, apply } } },
            });
        }
        else
        {
            if (connection.IsSignedOut)
            {
                Add("globe", T("Neu anmelden", "Sign in again"), () => Ui.MainOf(this)?.ShowConnect(null, connection), "MatButton.Primary").IsEnabled = !locked;
            }
            else
            {
                Add("refresh", T("Jetzt abgleichen", "Sync now"), () => SyncService.Kick(connection.Id));
            }

            Add("external", T("Im Browser öffnen", "Open in the browser"), () => Ui.OpenExternal(WebAddress(connection)));
        }

        if (!connection.IsLocal || lists == 0)
        {
            var disconnect = Add("logout", T("Trennen", "Disconnect"), () => _ = DisconnectAsync(connection), "MatButton.Danger");
            disconnect.IsEnabled = !locked;
            ActionBar.SetSeparated(disconnect, !connection.IsLocal);
        }

        var tile = Ui.IconTile(ConnectPage.IconOf(connection.Kind), 44, 22);
        tile.VerticalAlignment = VerticalAlignment.Top;
        tile.Margin = new Thickness(0, 0, 16, 0);
        if (actions.Children.Count > 0)
        {
            text.Children.Add(actions);
        }

        var card = Ui.Card(new DockPanel { Children = { Ui.Docked(tile, Dock.Left), text } }, new Thickness(18, 16));
        AutomationProperties.SetName(card, name);
        return card;
    }

    private static string ListCount(int lists) => lists == 1 ? T("1 Verkaufsliste", "1 sale list") : F("{0} Verkaufslisten", "{0} sale lists", lists);

    private static string Account(Connection connection) => connection.Email.Length > 0 && connection.Email != connection.PersonName ? $"{connection.PersonName} ({connection.Email})" : connection.PersonName;

    private static string WebAddress(Connection connection) => connection.Kind == ConnectionKind.MatCloud ? $"{connection.ServerUrl}/TapSale" : connection.ServerUrl;

    /// <summary>The state of a connection as MatDesktop's dot and word.</summary>
    internal static MatState StateOf(ConnectionStatus status) => MatState.Custom(SyncService.Describe(status), status.State switch
    {
        ConnectionState.Online or ConnectionState.Local => status.Pending > 0 ? "--mat-warning" : "--mat-success",
        ConnectionState.Connecting or ConnectionState.Syncing => "--mat-accent",
        ConnectionState.SignedOut => "--mat-danger",
        ConnectionState.Offline => "--mat-warning",
        _ => "--mat-text-faint",
    }, MatStateMark.Dot);

    private async Task DisconnectAsync(Connection connection)
    {
        var (pending, refused) = ConnectionService.Unsent(connection.Id);
        var name = ConnectionService.NameOf(connection);
        var message = connection.IsLocal
            ? T("Hier liegt keine Verkaufsliste mehr. Du kannst „Dieser Computer“ jederzeit wieder hinzufügen.", "No sale list is here any more. You can add “This computer” again at any time.")
            : F("TapSale meldet sich bei {0} ab und entfernt deren Verkaufslisten von diesem Computer. Dort bleibt alles, wie es ist.", "TapSale signs out of {0} and removes its sale lists from this computer. Everything stays as it is there.", name);
        if (pending + refused > 0)
        {
            message += Environment.NewLine + Environment.NewLine + F("Achtung: {0} Änderungen warten noch und {1} Verkäufe wurden nicht angenommen. Sie gehen dabei verloren.",
                "Careful: {0} changes still wait and {1} sales were not taken. They are lost by this.", pending, refused);
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("Von {0} trennen?", "Disconnect from {0}?", name), message, T("Trennen", "Disconnect"), isDestructive: true))
        {
            return;
        }

        await PageActions.RunAsync(PageMessage, () => ConnectionService.DisconnectAsync(connection.Id, loseUnsent: true), F("{0} ist getrennt.", "{0} is disconnected.", name));
    }

    private void OnAddConnectionClick(object? sender, RoutedEventArgs e) => Ui.MainOf(this)?.ShowConnect();

    // ---- Advanced ----------------------------------------------------------------------------------------------------

    private async void OnResetClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Einstellungen zurücksetzen?", "Reset settings?"),
                T("Erscheinungsbild, Kasse und Updates gehen auf den Anfang. Verbindungen, Verkaufslisten und Verkäufe bleiben.", "Appearance, till and updates go back to the start. Connections, sale lists and sales stay."),
                T("Zurücksetzen", "Reset"), isDestructive: true))
        {
            return;
        }

        Apply(() =>
        {
            SettingsService.Reset();
            PageMessage.Show(T("Die Einstellungen sind zurückgesetzt.", "The settings are reset."), InfoSeverity.Success);
        });
    }

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(AppPaths.DataDirectory);

    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }

    // ---- Updates -----------------------------------------------------------------------------------------------------

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            ShowUpdateResult(await UpdateCoordinator.CheckAsync());
        }
        catch (BusinessException exception)
        {
            UpdateMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            LastCheckText.Text = Formats.When(UpdateService.LastCheck);
        }
    }

    private void ShowUpdateResult(UpdateCheckResult result)
    {
        _availableUpdate = result.Manifest;
        InstallUpdateButton.IsVisible = result is { IsUpdateAvailable: true, CanInstall: true }; // else the message names the way
        UpdateMessage.Show(result.Message, result.HasFailed ? InfoSeverity.Warning : result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        try
        {
            await UpdateCoordinator.InstallAsync(_availableUpdate, new Progress<double>(value => UpdateProgress.Value = value), showWindow: true);
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException or IOException)
        {
            UpdateMessage.Show(F("Das Update ist fehlgeschlagen: {0}", "The update failed: {0}", exception.Message), InfoSeverity.Error);
            InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = true;
            UpdateProgress.IsVisible = false;
        }
    }

    /// <summary>An app MatLauncher keeps up to date: its page in the launcher (MatLauncher docs/MANAGED-APPS.md).</summary>
    private void OnShowInLauncherClick(object? sender, RoutedEventArgs e) => LauncherLink.ShowInLauncher();

    private void OnReleasePageClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(UpdateService.ReleasePageUrl(AppInfo.IsLocalBuild ? "release" : AppInfo.Channel));
}

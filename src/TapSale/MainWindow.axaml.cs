using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Core.Platform;
using TapSale.Pages;

namespace TapSale;

/// <summary>
/// The main window: the till, the sales, the report, the sale lists, what was not transferred, the settings and About in one window. Forms open on top of a page
/// and "Zurück" (or Esc) returns to it. With "Anwendung ins Tray minimieren" closing only hides the window. F11 leaves nothing but the till on the screen.
/// Keys: Einstellungen › Kasse lists them (<see cref="SettingsPage.TillKeys"/>).
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly TillPage _till = new();
    private readonly Lazy<SalesPage> _sales = new(() => new SalesPage());
    private readonly Lazy<SalePage> _sale = new(() => new SalePage());
    private readonly Lazy<ReportPage> _report = new(() => new ReportPage());
    private readonly Lazy<ShiftsPage> _shifts = new(() => new ShiftsPage());
    private readonly Lazy<ReportPage> _shift = new(() => new ReportPage(isOfShift: true));
    private readonly Lazy<ListsPage> _lists = new(() => new ListsPage());
    private readonly Lazy<ListForm> _listForm = new(() => new ListForm());
    private readonly Lazy<ProductForm> _productForm = new(() => new ProductForm());
    private readonly Lazy<CategoryForm> _categoryForm = new(() => new CategoryForm());
    private readonly Lazy<RefusedPage> _refused = new(() => new RefusedPage());
    private readonly Lazy<ConnectPage> _connect = new(() => new ConnectPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly MatNavItem _tillItem;
    private readonly MatNavItem _shiftsItem;
    private readonly MatNavItem _salesItem;
    private readonly MatNavItem _reportItem;
    private readonly MatNavItem _listsItem;
    private readonly MatNavItem _refusedItem;
    private bool _showsRefused;
    private readonly MatNavItem _settingsItem;
    private readonly Stack<(Control Page, MatNavItem? Item)> _history = new();
    private WindowState _stateBeforeFullScreen = WindowState.Normal;
    private bool _refreshPosted;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        RestorePlacement(new MatWindowPlacement(settings.WindowX, settings.WindowY, settings.WindowWidth, settings.WindowHeight, settings.IsWindowMaximized ? MatWindowMode.Maximized : MatWindowMode.Normal), new Size(1280, 840));
        PlacementChanged += (_, placement) =>
        {
            if (placement.Mode != MatWindowMode.FullScreen)
            {
                SettingsService.Remember(current => current with
                {
                    WindowX = placement.X,
                    WindowY = placement.Y,
                    WindowWidth = placement.Width,
                    WindowHeight = placement.Height,
                    IsWindowMaximized = placement.Mode == MatWindowMode.Maximized,
                });
            }
        };

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseOrHide();
        };

        var command = Ui.CommandKey.Name;
        _tillItem = new MatNavItem("calculator", T("Kasse", "Till"), $"{command}+1");
        _shiftsItem = new MatNavItem("clock", T("Kassenschicht", "Cash shift"), $"{command}+5");
        _salesItem = new MatNavItem("list", T("Verkäufe", "Sales"), $"{command}+2");
        _reportItem = new MatNavItem("chart-bar", T("Auswertung", "Report"), $"{command}+3");
        _listsItem = new MatNavItem("tag", T("Verkaufslisten", "Sale lists"), $"{command}+4");
        _refusedItem = new MatNavItem("alert", T("Nicht übertragen", "Not transferred"));
        _settingsItem = new MatNavItem("settings", T("Einstellungen", "Settings"), $"{command}+,");
        Nav.Items.AddRange([_tillItem, _shiftsItem, _salesItem, _reportItem, _listsItem]);
        Nav.Settings = _settingsItem;
        Nav.TitleBar = TitleBar;
        Nav.Version = AppInfo.Version;
        Nav.Channel = AppInfo.Channel;
        Nav.FoldShortcut = $"{command}+B";
        Nav.IsFolded = settings.IsSidebarCollapsed;
        Nav.ItemInvoked += (_, item) => Navigate(item);
        Nav.AboutRequested += (_, _) => ShowAbout();
        Nav.UpdateRequested += (_, _) => ShowSettings(SettingsPage.UpdatesTab);
        Nav.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            RefreshState();
        };
        AddToMenuFoot();
        ListButton.Click += (_, _) => ShowListMenu();

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnPreviewTextInput, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => LastActivity = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        DataEvents.Changed += OnDataChanged;
        SyncService.StatusChanged += OnStatusChanged;
        SettingsService.Changed += OnSettingsChanged;
        UpdateCoordinator.Checked += OnUpdateChecked;
        Closed += (_, _) =>
        {
            DataEvents.Changed -= OnDataChanged;
            SyncService.StatusChanged -= OnStatusChanged;
            SettingsService.Changed -= OnSettingsChanged;
            UpdateCoordinator.Checked -= OnUpdateChecked;
        };
        _scanner.Beginning += (_, _) => _till.BeginScan();
        WireForms();
        ShowTill();
        RefreshState();
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>The window was closed and TapSale does not live in the tray: end it.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>When somebody pressed a key or the mouse in this window last (an update waits for it).</summary>
    public DateTime LastActivity { get; private set; } = DateTime.UtcNow;

    /// <summary>An order is begun or a shift is open: an update waits.</summary>
    public bool IsSelling => _till.IsSelling;

    public bool IsSidebarCollapsed => Nav.IsFolded;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Nav.VersionButton;

    public bool IsFullScreen { get; private set; }

    public object? CurrentPage => PageHost.Content;

    internal MatNav Menu => Nav;

    internal TillPage TillPage => _till;

    internal SalesPage SalesPage => _sales.Value;

    internal SalePage SalePage => _sale.Value;

    internal ReportPage ReportPage => _report.Value;

    internal ShiftsPage ShiftsPage => _shifts.Value;

    /// <summary>The report of one shift.</summary>
    internal ReportPage ShiftPage => _shift.Value;

    internal ListsPage ListsPage => _lists.Value;

    internal ListForm ListForm => _listForm.Value;

    internal ProductForm ProductForm => _productForm.Value;

    internal CategoryForm CategoryForm => _categoryForm.Value;

    internal RefusedPage RefusedPage => _refused.Value;

    internal ConnectPage ConnectPage => _connect.Value;

    internal SettingsPage SettingsPage => _settings.Value;

    internal Button ConnectionButton { get; private set; } = null!;

    internal TextBlock ConnectionText { get; private set; } = null!;

    internal MatNavItem RefusedItem => _refusedItem;

    internal string ListTitle => ListText.Text ?? "";

    private Ellipse ConnectionDot { get; set; } = null!;

    public void ToggleSidebar() => Nav.IsFolded = !Nav.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front (the first time in full screen, when the setting says so).</summary>
    public void ShowFromTray()
    {
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        if (!_wasShown)
        {
            _wasShown = true;
            if (SettingsService.Get().StartInFullScreen && ListService.Current is not null && PageHost.Content == _till)
            {
                ToggleFullScreen();
            }
        }
    }

    private bool _wasShown;

    /// <summary>Full screen for a counter: the till alone, without the title bar and the menu.</summary>
    public void ToggleFullScreen()
    {
        if (!IsFullScreen)
        {
            ShowTill();
            if (PageHost.Content != _till)
            {
                return; // nothing to sell from yet
            }

            _stateBeforeFullScreen = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        }

        IsFullScreen = !IsFullScreen;
        TitleBar.IsVisible = Nav.IsVisible = !IsFullScreen;
        _till.ShowFullScreen(IsFullScreen);
        WindowState = IsFullScreen ? WindowState.FullScreen : _stateBeforeFullScreen;
    }

    // ---- Sections ------------------------------------------------------------------------------------------------------

    /// <summary>The till; without any connection the welcome in its place.</summary>
    public void ShowTill()
    {
        if (ConnectionService.List().Count == 0)
        {
            _connect.Value.Load(isFirst: true);
            ShowSection(_tillItem, _connect.Value);
            return;
        }

        ShowSection(_tillItem, _till);
    }

    public void ShowShifts() => ShowSection(_shiftsItem, _shifts.Value);

    /// <summary>The sales of one shift; its list becomes the open one.</summary>
    public void ShowSalesOf(ListKey key, Guid shiftId)
    {
        if (ListService.Current?.Key != key)
        {
            ListService.Open(key);
        }

        ShowSales();
        _sales.Value.ChooseShift(shiftId);
    }

    public void ShowSales() => ShowSection(_salesItem, _sales.Value);

    public void ShowReport() => ShowSection(_reportItem, _report.Value);

    public void ShowLists(ListKey? chosen = null)
    {
        ShowSection(_listsItem, _lists.Value);
        if (chosen is { } key)
        {
            _lists.Value.Choose(key);
        }
    }

    public void ShowRefused() => ShowSection(_refusedItem, _refused.Value);

    public void ShowSettings(string? tab = null)
    {
        ShowSection(_settingsItem, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout() => ShowSection(null, _about.Value);

    // ---- Pages on top --------------------------------------------------------------------------------------------------

    /// <summary>A sale list (null: a new one) on one of its tabs.</summary>
    public void ShowListForm(ListKey? key, string tab = ListForm.GeneralTab)
    {
        if (key is null && ConnectionService.List().Count == 0)
        {
            ShowTill();
            return;
        }

        _listForm.Value.Load(key, tab);
        Push(_listForm.Value);
    }

    /// <param name="barcode">A code nobody knew at the till: the new product gets it.</param>
    public void ShowProductForm(ListKey key, Guid? id, string? barcode = null)
    {
        _productForm.Value.Load(key, id, barcode: barcode);
        Push(_productForm.Value);
    }

    public void ShowCategoryForm(ListKey key, Guid? id)
    {
        _categoryForm.Value.Load(key, id);
        Push(_categoryForm.Value);
    }

    public void ShowSale(ListKey key, Guid saleId)
    {
        _sale.Value.Load(key, saleId);
        Push(_sale.Value);
    }

    /// <summary>One shift: its drawer and the numbers of its sales.</summary>
    public void ShowShift(ListKey key, Guid shiftId)
    {
        _shift.Value.LoadShift(key, shiftId);
        Push(_shift.Value);
    }

    /// <summary>"Verbindung hinzufügen", or signing a connection in again.</summary>
    public void ShowConnect(string? note = null, Connection? again = null)
    {
        _connect.Value.Load(isFirst: false, note, again);
        Push(_connect.Value);
    }

    /// <summary>Back to the page a form was opened from (the till when there is none).</summary>
    public void GoBack()
    {
        if (_history.Count == 0)
        {
            ShowTill();
            return;
        }

        var (page, item) = _history.Pop();
        Nav.Select(item);
        PageHost.Content = page;
    }

    private void Navigate(MatNavItem item)
    {
        if (item == _shiftsItem)
        {
            ShowShifts();
        }
        else if (item == _salesItem)
        {
            ShowSales();
        }
        else if (item == _reportItem)
        {
            ShowReport();
        }
        else if (item == _listsItem)
        {
            ShowLists();
        }
        else if (item == _refusedItem)
        {
            ShowRefused();
        }
        else if (item == _settingsItem)
        {
            ShowSettings();
        }
        else
        {
            ShowTill();
        }
    }

    private void ShowSection(MatNavItem? item, Control page)
    {
        if (IsFullScreen && page != _till)
        {
            ToggleFullScreen();
        }

        _history.Clear();
        Nav.Select(item);
        PageHost.Content = page;
    }

    private void Push(Control page)
    {
        if (IsFullScreen)
        {
            ToggleFullScreen();
        }

        if (PageHost.Content is Control current && current != page)
        {
            _history.Push((current, Nav.Current));
        }

        PageHost.Content = page;
    }

    /// <summary>What happens when a connection is made: the first one leads to the first sale list, a later one back to where it was asked for.</summary>
    private void WireForms() => _connect.Value.Connected = connection =>
    {
        var name = ConnectionService.NameOf(connection);
        if (_history.Count > 0)
        {
            GoBack();
            ShowInfo(connection.IsLocal ? T("„Dieser Computer“ ist hinzugefügt.", "“This computer” is added.") : F("Verbunden mit {0} als {1}.", "Connected to {0} as {1}.", name, connection.PersonName), InfoSeverity.Success);
            return;
        }

        if (connection.IsLocal)
        {
            ShowTill();
            ShowListForm(null);
            return;
        }

        ShowTill();
        _till.Message.Show(F("Verbunden mit {0} als {1}. Deine Verkaufslisten werden geladen.", "Connected to {0} as {1}. Your sale lists are loading.", name, connection.PersonName), InfoSeverity.Success);
    };

    /// <summary>
    /// A short message about what the person just did on the page shown (its message bar) – never as a notification of the desktop, which is only for what the
    /// person did not cause (TRAY-04).
    /// </summary>
    internal void ShowInfo(string message, InfoSeverity severity)
    {
        switch (PageHost.Content)
        {
            case Pages.SettingsPage settings:
                settings.ShowMessage(message, severity);
                break;
            case AboutPage about:
                about.ShowMessage(message, severity);
                break;
            case Pages.TillPage till:
                till.Message.Show(message, severity);
                break;
            case Control page when page.GetLogicalDescendants().OfType<PageFrame>().FirstOrDefault() is { } frame:
                frame.Message.Show(message, severity);
                break;
            default:
                Log.Warning($"Window: no place for a message on {PageHost.Content?.GetType().Name ?? "no page"}");
                break;
        }
    }

    // ---- Closing -------------------------------------------------------------------------------------------------------

    private void CloseOrHide()
    {
        if (TrayBehavior.MinimizeToTray)
        {
            if (IsFullScreen)
            {
                ToggleFullScreen();
            }

            Hide();
            TrayBehavior.ApplyDock(windowShown: false);
        }
        else
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The person closes the window. Not so when TapSale ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) hides, or ends TapSale when it does not live in the tray.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseOrHide();
        }

        base.OnClosing(e);
    }

    // ---- Keys ----------------------------------------------------------------------------------------------------------

    private readonly ScanReader _scanner = new();

    /// <summary>The clock of the scanner (tests type at their own speed).</summary>
    internal Func<TimeSpan> ScanClock { get; set; } = () => System.Diagnostics.Stopwatch.GetElapsedTime(0);

    private TimeSpan ScanTime => ScanClock();

    private bool IsTyping => FocusManager?.GetFocusedElement() is TextBox;

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        LastActivity = DateTime.UtcNow;
        if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None } && PageHost.Content == _till && _scanner.End(ScanTime) is { } code)
        {
            _till.Scan(code);
            e.Handled = true;
            return;
        }

        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        if (OperatingSystem.IsMacOS() && e is { Key: Key.F, KeyModifiers: KeyModifiers.Control | KeyModifiers.Meta })
        {
            ToggleFullScreen();
            e.Handled = true;
            return;
        }

        if (PageHost.Content == _till && _till.HandleKey(e, IsTyping))
        {
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.F11:
                ToggleFullScreen();
                break;
            case Key.Escape when IsFullScreen:
                ToggleFullScreen();
                break;
            case Key.D1 or Key.NumPad1 when withCommand:
                ShowTill();
                break;
            case Key.D2 or Key.NumPad2 when withCommand:
                ShowSales();
                break;
            case Key.D3 or Key.NumPad3 when withCommand:
                ShowReport();
                break;
            case Key.D4 or Key.NumPad4 when withCommand:
                ShowLists();
                break;
            case Key.D5 or Key.NumPad5 when withCommand:
                ShowShifts();
                break;
            case Key.L when withCommand && !IsFullScreen:
                ShowListMenu();
                break;
            case Key.OemComma when withCommand:
                ShowSettings();
                break;
            case Key.B when withCommand:
                ToggleSidebar();
                break;
            case Key.F1:
                ShowSettings(SettingsPage.TillTab);
                break;
            case Key.F5:
                SyncService.KickAll();
                break;
            case Key.Escape when OwnedWindows.Count == 0 && _history.Count > 0 && PageHost.Content is not Pages.ListForm { IsDragging: true }:
                GoBack();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnPreviewTextInput(object? sender, TextInputEventArgs e)
    {
        if (PageHost.Content != _till)
        {
            return;
        }

        _scanner.Type(e.Text, ScanTime);
        if (!IsTyping && _till.HandleText(e.Text))
        {
            e.Handled = true;
        }
    }

    // ---- The open list and the state -----------------------------------------------------------------------------------

    private void OnDataChanged(object? sender, DataChange change) => PostRefresh(change == DataChange.Connections);

    private void OnStatusChanged(object? sender, ConnectionStatus status) => PostRefresh(false);

    private void OnSettingsChanged(object? sender, AppSettings settings) => PostRefresh(false);

    private void OnUpdateChecked(object? sender, UpdateCheckResult result) => PostRefresh(false);

    private void PostRefresh(bool connectionsChanged)
    {
        if (connectionsChanged)
        {
            Ui.Post(LeaveOrShowWelcome);
        }

        if (_refreshPosted)
        {
            return;
        }

        _refreshPosted = true;
        Ui.Post(() =>
        {
            _refreshPosted = false;
            RefreshState();
        });
    }

    /// <summary>The first connection came by itself (MatLauncher's sign-in): the welcome makes way for the till; the last one went: it is back.</summary>
    private void LeaveOrShowWelcome()
    {
        var hasConnection = ConnectionService.List().Count > 0;
        if (hasConnection && PageHost.Content == _connect.Value && _history.Count == 0 && !_connect.Value.IsWaiting)
        {
            ShowTill();
        }
        else if (!hasConnection && PageHost.Content == _till)
        {
            ShowTill();
        }
    }

    private void RefreshState()
    {
        var list = ListService.Current;
        ListText.Text = list?.Name ?? T("Keine Verkaufsliste", "No sale list");
        ListPlace.Text = list is null ? "" : ConnectionService.NameOf(list.Connection);
        ListIcon.Icon = ConnectPage.IconOf(list?.Connection.Kind ?? ConnectionKind.Local);
        var switchText = F("Verkaufsliste {0} – wechseln", "Sale list {0} – switch", ListText.Text);
        AutomationProperties.SetName(ListButton, switchText);
        ToolTip.SetTip(ListButton, $"{T("Verkaufsliste wechseln", "Switch the sale list")} ({Ui.CommandKey.Name}+L)");

        var refused = RefusedService.Count;
        _refusedItem.Label = F("Nicht übertragen ({0})", "Not transferred ({0})", refused);
        // the entry stands there while there is something – and while its page is open, so that nobody is thrown out of it
        var wanted = refused > 0 || PageHost.Content is Pages.RefusedPage;
        if (wanted != Nav.Items.Contains(_refusedItem))
        {
            if (wanted)
            {
                Nav.Items.Add(_refusedItem);
                if (PageHost.Content is Pages.RefusedPage)
                {
                    Nav.Select(_refusedItem);
                }
            }
            else
            {
                Nav.Items.Remove(_refusedItem);
            }
        }

        Nav.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshConnections();
    }

    private void ShowListMenu()
    {
        var menu = new MenuFlyout();
        var current = ListService.Current?.Key;
        foreach (var group in ListService.List(withArchived: false).GroupBy(entry => entry.Connection.Id))
        {
            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }

            menu.Items.Add(new MenuItem { Header = ConnectionService.NameOf(group.First().Connection), IsEnabled = false });
            foreach (var entry in group)
            {
                var key = entry.Key;
                var item = new MenuItem { Header = entry.Name, Icon = new MatIcon { Icon = key == current ? "check" : "tag", Size = 16 } };
                item.Click += (_, _) =>
                {
                    ListService.Open(key);
                    if (PageHost.Content is not (Pages.SalesPage or Pages.ReportPage))
                    {
                        ShowTill();
                    }
                    else
                    {
                        (PageHost.Content as Pages.SalesPage)?.Refresh();
                        (PageHost.Content as Pages.ReportPage)?.Refresh();
                    }
                };
                menu.Items.Add(item);
            }
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        var manage = new MenuItem { Header = T("Verkaufslisten verwalten …", "Manage sale lists …"), Icon = new MatIcon { Icon = "list", Size = 16 } };
        manage.Click += (_, _) => ShowLists();
        menu.Items.Add(manage);
        var add = new MenuItem { Header = T("Neue Verkaufsliste …", "New sale list …"), Icon = new MatIcon { Icon = "plus", Size = 16 } };
        add.Click += (_, _) => ShowListForm(null);
        menu.Items.Add(add);
        menu.ShowAt(ListButton);
    }

    /// <summary>The state of the connections at the foot of the menu (above the version); a click opens Einstellungen › Verbindungen.</summary>
    private void AddToMenuFoot()
    {
        ConnectionDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        ConnectionText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 176 };
        ConnectionButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "cloud", Size = 18 }, ConnectionDot } }, ConnectionText },
            },
        }.Themed("MatButton.Ghost");
        ConnectionButton.Click += (_, _) =>
        {
            if (_showsRefused)
            {
                ShowRefused();
            }
            else
            {
                ShowSettings(SettingsPage.ConnectionsTab);
            }
        };
        Nav.Foot = new StackPanel { Margin = new Thickness(0, 10, 0, 8), Children = { ConnectionButton } };
    }

    /// <summary>One line for all connections: the one that needs attention most says what it is.</summary>
    private void RefreshConnections()
    {
        var all = ConnectionService.List().Select(connection => (Connection: connection, Status: SyncService.StatusOf(connection))).ToList();
        var remote = all.Where(entry => !entry.Connection.IsLocal).ToList();
        var pending = remote.Sum(entry => entry.Status.Pending);
        var worst = remote.OrderBy(entry => entry.Status.State switch
        {
            ConnectionState.SignedOut => 0,
            ConnectionState.Offline => 1,
            ConnectionState.Connecting or ConnectionState.Syncing => 2,
            ConnectionState.Off => 3,
            _ => 4,
        }).FirstOrDefault();
        var (text, color) = worst.Connection is null
            ? (all.Count == 0 ? T("Nicht verbunden", "Not connected") : T("Nur dieser Computer", "Only this computer"), all.Count == 0 ? "Mat.TextFaint" : "Mat.Success")
            : worst.Status.State switch
            {
                ConnectionState.SignedOut => (F("{0}: abgemeldet", "{0}: signed out", ConnectionService.NameOf(worst.Connection)), "Mat.Danger"),
                ConnectionState.Offline => (pending == 0 ? F("{0}: nicht erreichbar", "{0}: not reachable", ConnectionService.NameOf(worst.Connection)) : pending == 1 ? T("1 Änderung wartet", "1 change waits") : F("{0} Änderungen warten", "{0} changes wait", pending), "Mat.Warning"),
                ConnectionState.Connecting or ConnectionState.Syncing => (T("Gleiche ab …", "Syncing …"), "Mat.Accent"),
                ConnectionState.Off => (T("Noch nicht abgeglichen", "Not synced yet"), "Mat.TextFaint"),
                _ => (T("Alles übertragen", "All transferred"), "Mat.Success"),
            };
        // nobody may read "Alles übertragen" while a server refused something (the tray says the same)
        var refused = RefusedService.Count;
        _showsRefused = refused > 0 && worst.Status?.State != ConnectionState.SignedOut;
        if (_showsRefused)
        {
            (text, color) = (F("{0} nicht übertragen", "{0} not transferred", refused), "Mat.Danger");
        }

        ConnectionText.Text = text;
        ConnectionText.IsVisible = !IsSidebarCollapsed;
        ConnectionDot.Use(Shape.FillProperty, color);
        AutomationProperties.SetName(ConnectionButton, text);
        ToolTip.SetTip(ConnectionButton, all.Count == 0 ? text : string.Join(Environment.NewLine, all.Select(entry => $"{ConnectionService.NameOf(entry.Connection)}: {SyncService.Describe(entry.Status)}")));
    }
}

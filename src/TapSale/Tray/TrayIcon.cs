using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of every Mat tray –
/// "TapSale 1.0.0", the state in words, "TapSale öffnen", TapSale's own items (the sale lists to sell from, "Jetzt abgleichen"), "Einstellungen …", "Log-Ordner
/// öffnen", "Update installieren …" while one waits, "Beenden". The state is the dot of the icon: green when everything is transferred, amber while something
/// waits or a connection cannot be reached, red when one is signed out or a sale was refused.
/// Windows: a left click opens the window, the right button the menu; macOS: every click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int ListsInMenu = 8;

    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private bool _updateAvailable;
    private int _refreshPosted;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, () => _app.ExitApplication())
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () =>
            {
                Directory.CreateDirectory(AppPaths.LogDirectory);
                Ui.OpenExternal(AppPaths.LogDirectory);
            },
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        SyncService.StatusChanged += OnStatus;
        DataEvents.Changed += OnData;
        SettingsService.Changed += OnSettings;
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray over all connections.</summary>
    public static MatState State
    {
        get
        {
            var refused = RefusedService.Count;
            if (refused > 0)
            {
                return MatState.Custom(refused == 1 ? T("1 Eintrag nicht übertragen", "1 entry not transferred") : F("{0} Einträge nicht übertragen", "{0} entries not transferred", refused), "--mat-danger", MatStateMark.Dot);
            }

            var all = ConnectionService.List();
            foreach (var connection in all)
            {
                var status = SyncService.StatusOf(connection);
                if (status.State == ConnectionState.SignedOut)
                {
                    return MatState.Custom(F("{0}: abgemeldet", "{0}: signed out", ConnectionService.NameOf(connection)), "--mat-danger", MatStateMark.Dot);
                }

                if (status.State == ConnectionState.Offline || status is { Pending: > 0, State: not (ConnectionState.Syncing or ConnectionState.Connecting) })
                {
                    return MatState.Custom(status.Pending > 0 ? F("{0} Änderungen warten", "{0} changes wait", status.Pending) : F("{0} nicht erreichbar", "{0} not reachable", ConnectionService.NameOf(connection)), "--mat-warning", MatStateMark.Ring);
                }
            }

            return MatState.Custom(all.Count == 0 ? T("Noch nicht eingerichtet", "Not set up yet") : all.All(connection => connection.IsLocal) ? T("Bereit", "Ready") : T("Alles übertragen", "All transferred"),
                all.Count == 0 ? "--mat-text-faint" : "--mat-success", MatStateMark.Dot);
        }
    }

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://TapSale/Assets/tray-macos.png" : "avares://TapSale/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of TapSale's own (TRAY-04: only for what the person did not cause); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    public void Dispose()
    {
        SyncService.StatusChanged -= OnStatus;
        DataEvents.Changed -= OnData;
        SettingsService.Changed -= OnSettings;
        _tray.Dispose();
    }

    private void OnStatus(object? sender, ConnectionStatus status) => PostRefresh();

    private void OnData(object? sender, DataChange change) => PostRefresh();

    private void OnSettings(object? sender, AppSettings settings) => PostRefresh();

    /// <summary>Something changed: the menu, the tooltip and (only when the state looks different) the icon follow; coalesced.</summary>
    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPosted, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPosted, 0);
            Refresh();
        });
    }

    private void Refresh()
    {
        Update();
        _tray.Refresh();
    }

    /// <summary>The model: the state, TapSale's own items and whether an update waits.</summary>
    private void Update()
    {
        _menu.State = State;
        var current = ListService.Current;
        _menu.TooltipText = current is null ? State.Word : $"{current.Name} – {State.Word}";
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();
        var lists = ListService.List(withArchived: false);
        _menu.AddOwn(lists.Count == 0 ? T("Noch keine Verkaufsliste", "No sale list yet") : T("Verkaufen an", "Sell at"), null, enabled: false);
        foreach (var entry in lists.Take(ListsInMenu))
        {
            var key = entry.Key;
            _menu.AddOwn($"{(current?.Key == key ? "✓ " : "   ")}{MenuName(entry.Name)}", () =>
            {
                if (ListService.Find(key) is not null)
                {
                    ListService.Open(key);
                }

                _app.ShowMainWindow(window => window.ShowTill());
            });
        }

        _menu.AddOwnSeparator();
        _menu.AddOwn(T("Jetzt abgleichen", "Sync now"), SyncService.KickAll, enabled: ConnectionService.List().Any(connection => !connection.IsLocal && !connection.IsSignedOut));
    }

    private static string MenuName(string name) => name.Length <= 36 ? name : name[..35] + "…";
}

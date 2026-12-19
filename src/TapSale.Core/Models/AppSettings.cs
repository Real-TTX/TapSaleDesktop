using TapSale.Core.Printing;

namespace TapSale.Core.Models;

public enum ThemeChoice
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>How the till shows the products of the open list.</summary>
public enum TillView
{
    /// <summary>Large tiles with colour, icon or picture: for a finger.</summary>
    Tiles = 0,

    /// <summary>One line per product: for many products and a mouse.</summary>
    List = 1,
}

/// <summary>The settings of this computer (settings.json). Only <see cref="Business.SettingsService"/> writes them.</summary>
public sealed record AppSettings
{
    public ThemeChoice Theme { get; init; } = ThemeChoice.System;

    /// <summary>The language of the program: null = the system, "de" or "en" (MatDesktop's MatLanguage; takes effect at the next start).</summary>
    public string? Language { get; init; }

    // ---- Till ------------------------------------------------------------------------------------------------------

    public TillView TillView { get; init; } = TillView.Tiles;

    /// <summary>The till asks before the order is emptied ("Zurücksetzen").</summary>
    public bool ConfirmReset { get; init; } = true;

    /// <summary>After a sale its change stays on the till until the next product is tapped.</summary>
    public bool ShowLastChange { get; init; } = true;

    /// <summary>The till starts in full screen ("Vollbild beim Start").</summary>
    public bool StartInFullScreen { get; init; }

    /// <summary>The name of this till on its sales; empty: the name of this computer.</summary>
    public string DeviceName { get; init; } = "";

    /// <summary>The printer of the receipts; empty: the default one of the system.</summary>
    public string Printer { get; init; } = "";

    public ReceiptPaper Paper { get; init; } = ReceiptPaper.Automatic;

    /// <summary>A receipt comes out after every sale by itself.</summary>
    public bool PrintEveryReceipt { get; init; }

    /// <summary>The receipt opens after every sale; null: nobody chose, then at lists with a security device (<see cref="ShowsReceiptOf"/>).</summary>
    public bool? ShowEveryReceipt { get; init; }

    /// <summary>Whether the receipt opens after a sale of this list: with a security device it has to be handed out (§ 146a (2) AO).</summary>
    public bool ShowsReceiptOf(ListEntry list) => ShowEveryReceipt ?? list.IsFiscal;

    // ---- Updates --------------------------------------------------------------------------------------------------

    public bool CheckForUpdates { get; init; } = true;

    /// <summary>Full auto update: install new versions without asking (on by default, the setup offers it).</summary>
    public bool InstallUpdatesAutomatically { get; init; } = true;

    /// <summary>
    /// "Anwendung ins Tray minimieren" (installer.json, Einstellungen › Allgemein): on, the icon in the tray (macOS: the menu bar, in the Dock
    /// only while the window is open) and closing the window only hides it; off, no tray icon, closing the window ends TapSale and a start
    /// in the background shows the window. On by default (the tray standard of 13.12.2026): sales that wait are sent in the background.
    /// </summary>
    public bool MinimizeToTray { get; init; } = true;

    // ---- Remembered -----------------------------------------------------------------------------------------------

    /// <summary>Which till this is, for lists with a security device (TSE): made once, also when the settings are reset. Empty: not needed yet.</summary>
    public Guid TillId { get; init; }

    /// <summary>The list open on this computer: its connection and its id.</summary>
    public Guid CurrentConnection { get; init; }

    public Guid CurrentList { get; init; }

    /// <summary>Where the main window stood (device-independent pixels; no position yet: centred).</summary>
    public double WindowWidth { get; init; } = 1280;

    public double WindowHeight { get; init; } = 840;

    public int? WindowX { get; init; }

    public int? WindowY { get; init; }

    public bool IsWindowMaximized { get; init; }

    /// <summary>The menu at the left of the main window is folded to its icons.</summary>
    public bool IsSidebarCollapsed { get; init; }
}

namespace TapSale.Core.Infrastructure;

/// <summary>
/// Where TapSale keeps its own files on this computer: the store with the connections, their lists, sales and shifts and what still waits to be sent,
/// the settings, updates and logs.
///   Windows: %LocalAppData%\TapSale
///   macOS:   ~/Library/Application Support/TapSale
/// </summary>
public static class AppPaths
{
    /// <summary>Developers can point TapSale to a separate folder (sample data, screenshots) with this variable.</summary>
    public const string DataDirectoryVariable = "TAPSALE_DATA_DIR";

    private static string? _dataDirectoryOverride = FromVariable();

    public static string DataDirectory => _dataDirectoryOverride ?? Path.Combine(UserFolder(), AppInfo.ProductName);

    /// <summary>Connections, lists, sales, shifts, pictures and the outbox (SQLite).</summary>
    public static string DatabaseFile => Path.Combine(DataDirectory, "tapsale.db");

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static string UpdateDirectory => Path.Combine(DataDirectory, "updates");

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>True when a developer or a test pointed TapSale to its own folder: it is then its own instance.</summary>
    public static bool HasOverride => _dataDirectoryOverride is not null;

    /// <summary>Tests use a temporary folder.</summary>
    internal static void UseDirectoryForTests(string? directory) => _dataDirectoryOverride = directory ?? FromVariable();

    private static string? FromVariable() => NullIfEmpty(Environment.GetEnvironmentVariable(DataDirectoryVariable));

    private static string UserFolder() => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
        : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

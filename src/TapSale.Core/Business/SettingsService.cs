using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>
/// Reading and changing the settings of this computer. Every change is checked here (values, policy) before it is
/// saved; the UI only offers. <see cref="Changed"/> tells the app (theme, tray, updates) what is new.
/// </summary>
public static class SettingsService
{
    public const int MaxDeviceName = 60;

    /// <summary>Raised after every saved change that changed something (any thread).</summary>
    public static event EventHandler<AppSettings>? Changed;

    public static AppSettings Get() => SettingsStore.Read();

    /// <summary>The name of this till: the setting, else the name of this computer. The sales of this computer carry it.</summary>
    public static string DeviceName => Get().DeviceName is { Length: > 0 } name ? name : AppInfo.MachineName;

    /// <summary>The id this till has at a security device (TSE), made when it is asked for first.</summary>
    public static Guid TillId => Get().TillId is var known && known != Guid.Empty ? known : Save(latest => latest.TillId != Guid.Empty ? latest : latest with { TillId = Guid.NewGuid() }).TillId;

    /// <summary>Changes general settings; what the app remembers by itself is <see cref="Remember"/>.</summary>
    public static AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        AccessPolicy.EnsureConfigurationEditable();
        return Save(latest =>
        {
            var next = change(latest);
            next = next with { DeviceName = Limits.CleanName(next.DeviceName) };
            Validate(next);
            return next;
        });
    }

    /// <summary>All settings of this computer back to the start; what the app remembers (the window, the open list) and the connections stay.</summary>
    public static AppSettings Reset()
    {
        AccessPolicy.EnsureConfigurationEditable();
        return Save(latest => new AppSettings
        {
            TillId = latest.TillId,
            CurrentConnection = latest.CurrentConnection,
            CurrentList = latest.CurrentList,
            WindowWidth = latest.WindowWidth,
            WindowHeight = latest.WindowHeight,
            WindowX = latest.WindowX,
            WindowY = latest.WindowY,
            IsWindowMaximized = latest.IsWindowMaximized,
            IsSidebarCollapsed = latest.IsSidebarCollapsed,
        });
    }

    /// <summary>Things the app remembers by itself (window, menu, the open list, tiles or lines): no configuration lock.</summary>
    public static AppSettings Remember(Func<AppSettings, AppSettings> change) => Save(latest =>
    {
        var next = change(latest);
        return latest with
        {
            CurrentConnection = next.CurrentConnection,
            CurrentList = next.CurrentList,
            WindowWidth = Math.Clamp(next.WindowWidth, 720, 8000),
            WindowHeight = Math.Clamp(next.WindowHeight, 460, 5000),
            WindowX = next.WindowX,
            WindowY = next.WindowY,
            IsWindowMaximized = next.IsWindowMaximized,
            IsSidebarCollapsed = next.IsSidebarCollapsed,
            TillView = Enum.IsDefined(next.TillView) ? next.TillView : TillView.Tiles,
        };
    });

    /// <summary>One atomic change (the store's lock); <see cref="Changed"/> only when something really changed.</summary>
    private static AppSettings Save(Func<AppSettings, AppSettings> change)
    {
        var saved = SettingsStore.Update(change, out var changed);
        if (changed)
        {
            Changed?.Invoke(null, saved);
        }

        return saved;
    }

    private static void Validate(AppSettings settings)
    {
        if (!Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.TillView) || settings.Language is not (null or "de" or "en"))
        {
            throw new BusinessException(T("Diese Auswahl gibt es nicht.", "This choice does not exist."));
        }

        if (settings.DeviceName.Length > MaxDeviceName)
        {
            throw new BusinessException(F("Der Name der Kasse ist zu lang (höchstens {0} Zeichen).", "The name of the till is too long (at most {0} characters).", MaxDeviceName), nameof(AppSettings.DeviceName));
        }
    }
}

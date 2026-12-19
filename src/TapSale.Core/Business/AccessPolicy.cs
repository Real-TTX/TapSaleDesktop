using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>
/// The permission checks of the business layer. Every service calls them itself before it changes something, whatever
/// the UI shows or hides.
///
/// An administrator can restrict TapSale with machine policies (value 1 / true):
///   Windows: HKLM\SOFTWARE\Policies\TapSale (DWORD)
///   macOS:   a configuration profile for the domain info.schmoldt.tapsale.desktop (/Library/Managed Preferences)
/// Policies:
///   LockConfiguration   settings and connections are read-only (selling goes on)
///   DisableCloud        no connection to MatCloud
///   DisableServer       no connection to a TapSale server
///   DisableUpdates      no update check, no update installation
///   DisableDelete       no list and no product is deleted (archiving is allowed)
///
/// Besides the policies every change of a list checks the role of the person (<see cref="EnsureMay"/>), the same way the server does: what a role may not do is
/// refused here before it is written down, whether a window offers it or not.
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.tapsale.desktop";

    private const string PolicyKeyPath = @"SOFTWARE\Policies\TapSale";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static (DateTime Written, Dictionary<string, bool> Values) _macPolicies = (DateTime.MinValue, []);

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool IsDeleteDisabled => _readPolicy("DisableDelete");

    public static bool IsServerDisabled => _readPolicy("DisableServer");

    public static void EnsureDeleteAllowed()
    {
        if (IsDeleteDisabled)
        {
            throw new BusinessException(T("Löschen wurde von einem Administrator deaktiviert (Richtlinie DisableDelete).", "Deleting was turned off by an administrator (policy DisableDelete)."));
        }
    }

    /// <summary>Whether a kind of connection may be used on this computer (checked when it is made and before every round of its sync).</summary>
    public static bool IsConnectionAllowed(ConnectionKind kind) => kind switch
    {
        ConnectionKind.MatCloud => !IsCloudDisabled,
        ConnectionKind.Server => !IsServerDisabled,
        _ => true,
    };

    public static void EnsureConnectionAllowed(ConnectionKind kind)
    {
        if (!IsConnectionAllowed(kind))
        {
            throw new BusinessException(kind == ConnectionKind.MatCloud
                ? T("MatCloud wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).", "MatCloud was turned off by an administrator (policy DisableCloud).")
                : T("Verbindungen zu einem Server wurden von einem Administrator deaktiviert (Richtlinie DisableServer).", "Connections to a server were turned off by an administrator (policy DisableServer)."));
        }
    }

    /// <summary>What a person does with a list.</summary>
    public enum ListAction
    {
        Sell,
        Edit,
        Cancel,
        SeeMembers,
        Share,
        Leave,
        Delete,
    }

    /// <summary>Whether the role of the person allows it (docs/APP-API.md: owner, manager, seller).</summary>
    public static bool May(ListEntry entry, ListAction action) => action switch
    {
        ListAction.Sell => entry.CanSell,
        ListAction.Edit => entry.CanEdit,
        ListAction.Cancel => entry.CanCancel,
        ListAction.SeeMembers => entry.CanSeeMembers,
        ListAction.Share => entry.CanShare,
        ListAction.Leave => entry.CanLeave,
        ListAction.Delete => entry.IsOwner && !IsDeleteDisabled,
        _ => false,
    };

    public static void EnsureMay(ListEntry entry, ListAction action)
    {
        if (action == ListAction.Delete)
        {
            EnsureDeleteAllowed();
        }

        if (May(entry, action))
        {
            return;
        }

        throw new BusinessException(action switch
        {
            ListAction.Sell => F("„{0}“ ist archiviert: hier wird nicht mehr verkauft.", "“{0}” is archived: nothing is sold here any more.", entry.Name),
            ListAction.Cancel => T("Stornieren dürfen nur Eigentümer und Verwalter der Verkaufsliste.", "Only the owner and the managers of the sale list may cancel."),
            ListAction.Share when entry.Connection.IsLocal => T("Eine Liste auf diesem Computer hat keine anderen Personen. Übertrage sie nach MatCloud oder auf einen Server, um sie zu teilen.",
                "A list on this computer has no other people. Transfer it to MatCloud or to a server to share it."),
            ListAction.Share => T("Nur der Eigentümer teilt die Verkaufsliste.", "Only the owner shares the sale list."),
            ListAction.Delete => T("Nur der Eigentümer löscht die Verkaufsliste.", "Only the owner deletes the sale list."),
            ListAction.Leave => T("Der Eigentümer kann die Verkaufsliste nicht verlassen.", "The owner cannot leave the sale list."),
            _ => T("Das dürfen nur Eigentümer und Verwalter der Verkaufsliste.", "Only the owner and the managers of the sale list may do this."),
        });
    }

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException(T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).", "The settings were locked by an administrator (policy LockConfiguration)."));
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException(T("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).", "Updates were turned off by an administrator (policy DisableUpdates)."));
        }
    }

    /// <summary>Tests replace the registry with their own answers.</summary>
    internal static void UsePolicyReaderForTests(Func<string, bool>? reader) => _readPolicy = reader ?? ReadMachinePolicy;

    private static bool ReadMachinePolicy(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicy(name);
        }

        return OperatingSystem.IsMacOS() && ReadMacPolicies().GetValueOrDefault(name);
    }

    [SupportedOSPlatform("windows")]
    private static bool ReadWindowsPolicy(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) is int value && value == 1;
    }

    /// <summary>The managed preferences are a (binary) plist; plutil turns it into JSON. Read again only after a change.</summary>
    private static Dictionary<string, bool> ReadMacPolicies()
    {
        var written = File.Exists(MacPolicyFile) ? File.GetLastWriteTimeUtc(MacPolicyFile) : DateTime.MinValue;
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, bool>();
        if (written != DateTime.MinValue)
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "json", "-o", "-", MacPolicyFile })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var json = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    values[property.Name] = property.Value.ValueKind == JsonValueKind.True ||
                                            (property.Value.ValueKind == JsonValueKind.Number && property.Value.GetInt32() == 1);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warning($"Could not read the policies in {MacPolicyFile}: {exception.Message}");
            }
        }

        _macPolicies = (written, values);
        return values;
    }
}

using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatDesktop;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TrayIcon = TapSale.Tray.TrayIcon;

namespace TapSale.UiTests;

/// <summary>
/// The program as a whole: every picture of the snapshot (every page, dialog and step of the setup in light and dark), the same once in English without a German
/// text, the tray menu, the copies of MatDesktop and of MatCloud's contract, the sources (no colour of their own, no text in one language only).
/// </summary>
public sealed partial class ProgramTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose()
    {
        Snapshot.InspectForTests = null;
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [AvaloniaFact]
    public void The_snapshot_draws_every_window_in_light_and_dark()
    {
        var folder = Path.Combine(_data.Folder, "pictures");
        var report = Snapshot.Render(folder);
        Assert.Equal(Snapshot.FileNames.Order(), report.Written.Concat(report.Skipped.Select(skipped => skipped.File)).Order());
        Assert.All(report.Written, file => Assert.True(new FileInfo(Path.Combine(folder, file)).Length > 300, file));
        Assert.Equal(Snapshot.FileNames.Count, Snapshot.FileNames.Distinct().Count());
    }

    /// <summary>MatDesign docs/LANGUAGES.md, section 6: what a person reads or hears in any window of the English program.</summary>
    [AvaloniaFact]
    public void Every_window_speaks_english()
    {
        App.ApplyLanguage("en");
        Assert.False(MatLanguage.IsGerman);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        Snapshot.InspectForTests = (name, window) =>
        {
            foreach (var text in TextsOf(window).Where(text => text != "Deutsch" && GermanWord().IsMatch(text)))
            {
                found.Add($"{name}: {text}");
            }
        };
        Snapshot.Render(Path.Combine(_data.Folder, "english"), ["light"]);
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Kasse|Verkauf|Verkaufsliste|Liste|Listen|Einstellungen|Produkt|Produkte|Kategorie|Schicht|Bestellung|Summe|Heute|Gestern|Speichern|Abbrechen|Ordner|Datei|Uhr|Strg|Eingabe|Entf|Neu|Anmelden|Trennen|Verbindungen?|Pfand|Beleg|Storno|Betrag|Preis|Bezahlen|Passend)\b")]
    private static partial Regex GermanWord();

    private static IEnumerable<string> TextsOf(TopLevel window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)).Distinct();
        return controls.SelectMany(TextsOf).Where(text => !string.IsNullOrWhiteSpace(text)).Select(text => text!.Trim());
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }

    [AvaloniaFact]
    public void The_tray_menu_is_in_the_order_of_the_family_and_tells_the_state()
    {
        Assert.Equal("Noch nicht eingerichtet", TrayIcon.State.Word);
        var key = TestData.AddFair();
        TestData.AddFair("Winterfest");
        using var tray = new TrayIcon(App.Instance);
        var entries = tray.Menu.Build().Where(entry => entry.Role != MatTrayRole.Separator).Select(entry => entry.Text.Trim()).ToList();
        Assert.StartsWith("TapSale ", entries[0]);
        Assert.Equal(["Bereit", "TapSale öffnen", "Verkaufen an", "Sommerfest", "✓ Winterfest", "Jetzt abgleichen", "Einstellungen …", "Log-Ordner öffnen", "Beenden"], entries.Skip(1));
        tray.SetUpdateAvailable(true);
        Assert.Contains(tray.Menu.Build(), entry => entry.Text.StartsWith("Update installieren", StringComparison.Ordinal));
        tray.Menu.Build().First(entry => entry.Text.Trim() == "Sommerfest").Run?.Invoke();
        Assert.Equal(key, ListService.Current!.Key);

        var sample = SampleData.Create();
        SyncService.Report(new ConnectionStatus(sample.Server.Id, ConnectionState.Offline, "Nicht da"));
        Assert.Equal(("kasse.example.com nicht erreichbar", "--mat-warning"), (TrayIcon.State.Word, TrayIcon.State.ColorToken));
        ConnectionService.SignedOut(sample.Cloud.Id);
        Assert.Equal(("MatCloud: abgemeldet", "--mat-danger"), (TrayIcon.State.Word, TrayIcon.State.ColorToken));
    }

    [AvaloniaFact]
    public void The_options_of_the_setup_are_those_of_installer_json()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.Equal(["autostart", "tray", "shortcut", "updates"], Setup.TapSaleSetup.Options().Select(option => option.Key));
        var choices = Setup.TapSaleSetup.Choices(new Dictionary<string, bool> { ["autostart"] = false, ["tray"] = true, ["shortcut"] = false, ["updates"] = true });
        Assert.Equal((false, true, false, true), (choices.Autostart, choices.MinimizeToTray, choices.DesktopShortcut, choices.AutomaticUpdates));
    }

    [Fact]
    public void No_window_writes_a_colour_of_its_own()
    {
        // the colours a person chose for a product are data: ProductParts.DataBrush is the one place that makes a brush of them; paper is white in both looks (PaperView)
        var literal = new Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{8}\b|\bColor\.(Parse|FromRgb|FromArgb)|\bColors\.\w+|\bBrushes\.\w+");
        Assert.Empty(Sources("TapSale").SelectMany(file => File.ReadAllLines(file).Select((line, index) => (file, line, index)))
            .Where(item => literal.IsMatch(item.line) && Path.GetFileName(item.file) is not ("ProductParts.cs" or "PaperView.cs" or "SelfTest.cs") && !item.line.Contains("public const string Accent", StringComparison.Ordinal))
            .Select(item => $"{Path.GetFileName(item.file)}:{item.index + 1}: {item.line.Trim()}"));
    }

    /// <summary>MatDesign docs/LANGUAGES.md, section 6: a text with a German letter is the first half of a pair, or it stands on this list with a reason.</summary>
    [Fact]
    public void No_text_is_german_only()
    {
        // ProductColors has its pairs in a record, the self test runs in German, LinuxApp is a copy from MatLauncher with pairs of its own, a problem report is a file for the developer
        string[] allowed = ["ProductColors.cs", "SelfTest.cs", "ProblemReports.cs", "LinuxApp.cs"];
        var literal = new Regex("\"(?:[^\"\\\\]|\\\\.)*[äöüÄÖÜß](?:[^\"\\\\]|\\\\.)*\"");
        var pair = new Regex("(?:\\bT\\(|\\bF\\(|MatLanguage\\.T\\()\\s*@?\\$?$");
        var findings = new List<string>();
        foreach (var file in Sources("TapSale").Concat(Sources("TapSale.Core")).Where(file => file.EndsWith(".cs", StringComparison.Ordinal) && !allowed.Contains(Path.GetFileName(file))))
        {
            var text = string.Join('\n', File.ReadAllLines(file).Select(line => line.TrimStart().StartsWith("//", StringComparison.Ordinal) ? "" : line));
            findings.AddRange(literal.Matches(text).Where(match => !pair.IsMatch(text[Math.Max(0, match.Index - 40)..match.Index])).Select(match => $"{Path.GetFileName(file)}: {match.Value}"));
        }

        Assert.Empty(findings);
    }

    [Theory]
    [InlineData("TapSale", "MatDesktop", "matdesktop.version", "MatDesktop ")]
    [InlineData("TapSale.Core", "MatCloud", "matcloud.version", "MatCloud.Contract ")]
    public void The_copies_are_unchanged(string project, string folder, string manifest, string name)
    {
        // copied from MatDesign and MatCloud, never edited here: every file matches the hash its manifest names
        var root = Path.Combine(Repository.Root, "src", project, folder);
        var lines = File.ReadAllLines(Path.Combine(root, manifest));
        Assert.StartsWith(name, lines[0]);
        var listed = new List<string>();
        foreach (var line in lines.Skip(1).Where(line => line.Length > 0))
        {
            var (hash, file) = (line[..64], line[66..]);
            listed.Add(file);
            var text = File.ReadAllText(Path.Combine(root, file)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.True(hash == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))), $"{folder}/{file} was changed: copy it again instead of editing it");
        }

        Assert.Equal(listed.Order(), Directory.GetFiles(root, "*.*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(root, file).Replace('\\', '/')).Where(file => file != manifest).Order());
    }

    private static IEnumerable<string> Sources(string project)
    {
        var root = Path.Combine(Repository.Root, "src", project);
        return Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories).Where(file => Path.GetExtension(file) is ".cs" or ".axaml"
            && Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar)[0] is not ("MatDesktop" or "MatCloud" or "obj" or "bin"));
    }
}

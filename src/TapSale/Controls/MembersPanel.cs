using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using TapSale.Core.Business;
using TapSale.Core.Models;
using TapSale.Dialogs;

namespace TapSale.Controls;

/// <summary>
/// "Teilen": the people of a list. The owner adds somebody by e-mail or sign-in name, gives them a role, changes it or takes the list back; a manager sees who is
/// there. A list of this computer says where it has to go first.
/// </summary>
internal sealed class MembersPanel : UserControl
{
    private static readonly ListRole[] Roles = [ListRole.Seller, ListRole.Manager];

    private readonly InfoBar _message = new();
    private readonly FormFields _fields = new();
    private readonly TextBox _person = new() { Watermark = T("E-Mail oder Anmeldename", "E-mail or sign-in name"), Width = 320 };
    private readonly ComboBox _role = new() { MinWidth = 150 };
    private readonly Button _add = Ui.Button("plus", T("Teilen", "Share"), "MatButton.Primary");
    private readonly StackPanel _addPart;
    private readonly DataTable<ListMember> _table = new(T("Personen", "People"));
    private readonly Button _changeRole = Ui.Button("refresh", T("Rolle ändern", "Change role"));
    private readonly Button _remove = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");
    private readonly DockPanel _people;
    private readonly ContentControl _instead = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private ListKey? _key;
    private int _loading;

    public MembersPanel()
    {
        AutomationProperties.SetName(_person, T("E-Mail oder Anmeldename", "E-mail or sign-in name"));
        AutomationProperties.SetName(_role, T("Rolle", "Role"));
        _role.ItemsSource = Roles.Select(role => DomainTexts.Role(role, MatLanguage.Code)).ToList();
        _role.SelectedIndex = 0;
        _add.Click += async (_, _) => await AddAsync();
        _person.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                await AddAsync();
            }
        };
        _table
            .AddColumn(T("Name", "Name"), "1.4*", member => DataTable<ListMember>.TextCell(member.IsYou ? F("{0} (du)", "{0} (you)", member.Name) : member.Name, isStrong: true))
            .AddColumn(T("E-Mail", "E-mail"), "1.6*", member => DataTable<ListMember>.TextCell(member.Email, "Mat.TextMuted"))
            .AddColumn(T("Rolle", "Role"), "150", member => new StatePill(DomainTexts.Role(member.Role, MatLanguage.Code), member.Role switch { ListRole.Owner => "key", ListRole.Manager => "edit", _ => "calculator" }, member.Role == ListRole.Seller ? Tone.Info : Tone.Accent));
        _table.EmptyText = T("Noch mit niemandem geteilt.", "Not shared with anybody yet.");
        _table.SelectionChanged += (_, _) => UpdateActions();
        _changeRole.Click += async (_, _) => await ChangeRoleAsync();
        _remove.Click += async (_, _) => await RemoveAsync();
        ActionBar.SetSeparated(_remove, true);

        var field = _fields.Add(nameof(MemberInput.Person), T("Mit wem?", "With whom?"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _person, _role, _add } },
            T("Die Person braucht ein Konto am selben Ort. Verkäufer verkaufen und sehen ihre eigenen Verkäufe; Verwalter ändern auch Produkte, stornieren und sehen alles.",
                "The person needs an account at the same place. Sellers sell and see their own sales; managers also change products, cancel and see everything."));
        _addPart = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, Children = { field } };
        var top = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { _message, _addPart } };
        var foot = new ActionBar { Margin = new Thickness(0, 14, 0, 0), Children = { _changeRole, _remove } };
        _people = new DockPanel { Children = { Ui.Docked(top, Dock.Top), Ui.Docked(foot, Dock.Bottom), _table } };
        Content = new Panel { Children = { _people, _instead } };
        AttachedToVisualTree += async (_, _) => await ReloadAsync();
    }

    internal DataTable<ListMember> Table => _table;

    internal TextBox PersonBox => _person;

    internal ComboBox RoleBox => _role;

    internal Button AddButton => _add;

    internal Button ChangeRoleButton => _changeRole;

    internal Button RemoveButton => _remove;

    internal InfoBar Message => _message;

    internal FormFields Fields => _fields;

    /// <summary>True while the host is asked (tests).</summary>
    internal bool IsLoading => _loading > 0;

    /// <summary>The pictures show fixed people instead of asking a host.</summary>
    internal void ShowForSnapshot(IReadOnlyList<ListMember> members)
    {
        _message.Hide();
        _table.SetItems(members, member => member.Id);
        _table.SelectedItem = members[^1];
        UpdateActions();
    }

    public void Load(ListKey? key)
    {
        _key = key;
        _message.Hide();
        _fields.Clear();
        _person.Text = "";
        _table.SetItems([]);
        _instead.Content = null;
        if (key is { } known && ListService.Find(known) is { } entry)
        {
            if (entry.Connection.IsLocal)
            {
                var move = Ui.Button("upload", T("Zu den Verkaufslisten", "To the sale lists"), "MatButton.Primary");
                move.Click += (_, _) => Ui.MainOf(this)?.ShowLists(known);
                _instead.Content = new EmptyState("users", T("Nur auf diesem Computer", "Only on this computer"),
                    T("Übertrage die Verkaufsliste nach MatCloud oder auf einen Server („Übertragen nach …“). Dann kannst du sie mit anderen teilen.",
                        "Transfer the sale list to MatCloud or a server (“Transfer to …”). Then you can share it with others."), move);
            }
            else if (!entry.CanSeeMembers)
            {
                _instead.Content = new EmptyState("users", F("Geteilt von {0}", "Shared by {0}", entry.List.Owner.Name),
                    T("Wer sonst noch mitverkauft, sehen Eigentümer und Verwalter der Verkaufsliste.", "The owner and the managers of the sale list see who else sells."));
            }

            _addPart.IsVisible = entry.CanShare;
        }

        _people.IsVisible = _instead.Content is null;
        UpdateActions();
        if (IsAttachedToVisualTreeNow)
        {
            _ = ReloadAsync();
        }
    }

    private bool IsAttachedToVisualTreeNow => TopLevel.GetTopLevel(this) is not null;

    private async Task ReloadAsync()
    {
        if (Snapshot.IsDrawing || _key is not { } key || ListService.Find(key) is not { CanSeeMembers: true })
        {
            return;
        }

        _loading++;
        try
        {
            var members = await MemberService.ListAsync(key);
            if (_key == key)
            {
                _table.SetItems(members, member => member.Id, selectFirst: false);
                UpdateActions();
            }
        }
        catch (BusinessException exception)
        {
            if (_key == key)
            {
                _message.Show(F("Die Personen können gerade nicht geladen werden: {0}", "The people cannot be loaded right now: {0}", exception.Message), InfoSeverity.Warning);
            }
        }
        finally
        {
            _loading--;
        }
    }

    private async Task AddAsync()
    {
        if (_key is not { } key)
        {
            return;
        }

        _add.IsEnabled = false;
        var person = (_person.Text ?? "").Trim();
        if (await PageActions.RunAsync(_message, () => MemberService.AddAsync(key, person, Roles[Math.Max(0, _role.SelectedIndex)]), F("Geteilt mit {0}.", "Shared with {0}.", person), _fields))
        {
            _person.Text = "";
            await ReloadAsync();
        }

        _add.IsEnabled = true;
    }

    private async Task ChangeRoleAsync()
    {
        if (_key is { } key && _table.SelectedItem is { Role: not ListRole.Owner } member)
        {
            var role = Other(member.Role);
            if (await PageActions.RunAsync(_message, () => MemberService.SetRoleAsync(key, member.Id, role), F("{0} ist jetzt {1}.", "{0} is {1} now.", member.Name, DomainTexts.Role(role, MatLanguage.Code))))
            {
                await ReloadAsync();
            }
        }
    }

    private async Task RemoveAsync()
    {
        if (_key is { } key && _table.SelectedItem is { Role: not ListRole.Owner } member
            && await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("{0} entfernen?", "Remove {0}?", member.Name), F("{0} sieht die Verkaufsliste danach nicht mehr. Die Verkäufe von {0} bleiben in der Liste.", "{0} no longer sees the sale list then. The sales of {0} stay in the list.", member.Name),
                T("Entfernen", "Remove"), isDestructive: true)
            && await PageActions.RunAsync(_message, () => MemberService.RemoveAsync(key, member.Id), F("{0} ist entfernt.", "{0} is removed.", member.Name)))
        {
            await ReloadAsync();
        }
    }

    private static ListRole Other(ListRole role) => role == ListRole.Manager ? ListRole.Seller : ListRole.Manager;

    private void UpdateActions()
    {
        var canShare = _key is { } key && ListService.Find(key)?.CanShare == true;
        var member = _table.SelectedItem;
        var canChange = canShare && member is { Role: not ListRole.Owner };
        _changeRole.IsVisible = _remove.IsVisible = canShare;
        _changeRole.IsEnabled = _remove.IsEnabled = canChange;
        var label = canChange ? F("Zu „{0}“ machen", "Make “{0}”", DomainTexts.Role(Other(member!.Role), MatLanguage.Code)) : T("Rolle ändern", "Change role");
        _changeRole.Content = new IconLabel { Icon = "refresh", Text = label };
        AutomationProperties.SetName(_changeRole, label);
    }
}

using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Models;
using TapSale.Dialogs;

namespace TapSale.Pages;

/// <summary>
/// "Verkaufslisten": the lists of every connection. One is open at the till; from here a list is made, changed, duplicated, shared, archived, moved from this
/// computer to a connection, deleted, or – when somebody else shared it – left. What a role may not do is not offered.
/// </summary>
internal sealed class ListsPage : UserControl
{
    private readonly PageFrame _frame = new(T("Verkaufslisten", "Sale lists"), T("Eine Verkaufsliste ist, was an einem Stand oder auf einem Fest verkauft wird: Produkte, Verkäufe, Schichten und die Menschen, mit denen du sie teilst.",
        "A sale list is what is sold at a stand or an event: products, sales, shifts and the people you share it with."));
    private readonly EntryList<ListEntry> _list;
    private readonly Button _open = Ui.Button("calculator", T("An die Kasse", "To the till"), "MatButton.Primary");
    private readonly Button _add = Ui.Button("plus", T("Neue Verkaufsliste", "New sale list"));
    private readonly Button _edit = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _duplicate = Ui.Button("copy", T("Duplizieren", "Duplicate"));
    private readonly Button _move = Ui.Button("upload", T("Übertragen nach …", "Transfer to …"));
    private readonly Button _archive = Ui.Button("archive", "");
    private readonly Button _leave = Ui.Button("logout", T("Verlassen", "Leave"), "MatButton.Danger");
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private readonly CheckBox _archived;
    private bool _refreshPosted;

    public ListsPage()
    {
        _list = new EntryList<ListEntry>(T("Verkaufslisten suchen", "Search sale lists"), T("Verkaufslisten", "Sale lists"), () => ListService.List(),
            (entry, search) => EntryList<ListEntry>.Has(entry.Name, search) || EntryList<ListEntry>.Has(ConnectionService.NameOf(entry.Connection), search), entry => entry.Key);
        _archived = _list.Toolbar.AddSwitch(T("Archivierte zeigen", "Show archived"));
        _list.Arrange = entries => entries.Where(entry => _archived.IsChecked == true || entry.List.IsActive).OrderBy(entry => !entry.List.IsActive);
        _list.Table
            .AddColumn(T("Verkaufsliste", "Sale list"), "2*", NameCell)
            .AddColumn(T("Ort", "Place"), "1.4*", entry => DataTable<ListEntry>.TextCell(ConnectionService.NameOf(entry.Connection), "Mat.TextMuted"))
            .AddColumn(T("Produkte", "Products"), "100", entry => DataTable<ListEntry>.TextCell(Formats.Count(ListService.ProductsOf(entry.List).Count)), alignRight: true)
            .AddColumn(T("Deine Rolle", "Your role"), "130", entry => DataTable<ListEntry>.TextCell(DomainTexts.Role(entry.List.Role, MatLanguage.Code)))
            .AddColumn(T("Geteilt", "Shared"), "150", entry => DataTable<ListEntry>.TextCell(SharedText(entry), "Mat.TextMuted"))
            .AddColumn(T("Zustand", "State"), "140", StateOf);
        _list.Table.EmptyText = T("Noch keine Verkaufsliste – lege eine an.", "No sale list yet – add one.");
        _list.Table.ItemActivated += (_, entry) => Open(entry);
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _open.Click += (_, _) => With(Open);
        _add.Click += (_, _) => Ui.MainOf(this)?.ShowListForm(null);
        _edit.Click += (_, _) => With(entry => Ui.MainOf(this)?.ShowListForm(entry.Key));
        _duplicate.Click += async (_, _) => await WithAsync(DuplicateAsync);
        _move.Click += (_, _) => With(ShowTargets);
        _archive.Click += async (_, _) => await WithAsync(entry => PageActions.RunAsync(_frame.Message, () =>
        {
            ListService.SetArchived(entry.Key, entry.List.IsActive);
            return Task.CompletedTask;
        }, entry.List.IsActive ? F("„{0}“ ist archiviert.", "“{0}” is archived.", entry.Name) : F("„{0}“ ist wieder aktiv.", "“{0}” is active again.", entry.Name)));
        _leave.Click += async (_, _) => await WithAsync(LeaveAsync);
        _delete.Click += async (_, _) => await WithAsync(entry => DeleteAsync(this, _frame.Message, entry));
        ActionBar.SetSeparated(_leave, true);
        ActionBar.SetSeparated(_delete, true);
        _frame.AddHeaderButton(_add);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = _list.Table;
        _frame.SetFooter(new ActionBar { Children = { _open, _edit, _duplicate, _move, _archive, _leave, _delete } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => DataEvents.Changed += OnDataChanged, () => DataEvents.Changed -= OnDataChanged, Refresh);
    }

    internal DataTable<ListEntry> Table => _list.Table;

    internal Button OpenButton => _open;

    internal Button AddButton => _add;

    internal Button DuplicateButton => _duplicate;

    internal Button MoveButton => _move;

    internal Button ArchiveButton => _archive;

    internal Button DeleteButton => _delete;

    internal Button LeaveButton => _leave;

    internal CheckBox ArchivedSwitch => _archived;

    internal InfoBar Message => _frame.Message;

    public void Choose(ListKey key)
    {
        _list.ChosenKey = key;
        Refresh();
    }

    public void Refresh()
    {
        _list.ChosenKey ??= ListService.Current?.Key;
        _list.Refresh();
        UpdateActions();
    }

    /// <summary>Asks and deletes a list; one with sales wants its name typed (also for the form).</summary>
    internal static async Task<bool> DeleteAsync(Control owner, InfoBar message, ListEntry entry)
    {
        string? name = null;
        if (ListService.HasSales(entry.Key))
        {
            name = await AskTextDialog.AskAsync(Ui.WindowOf(owner), F("„{0}“ mit allen Verkäufen löschen?", "Delete “{0}” with all its sales?", entry.Name),
                T("Produkte, Verkäufe und Schichten dieser Liste werden endgültig gelöscht, auch für alle, mit denen sie geteilt ist. Archivieren behält sie. Gib zum Löschen den Namen der Liste ein.",
                    "The products, sales and shifts of this list are deleted for good, also for everybody it is shared with. Archiving keeps them. Type the name of the list to delete it."),
                T("Name der Verkaufsliste", "Name of the sale list"), T("Löschen", "Delete"), isDestructive: true);
            if (name is null)
            {
                return false;
            }
        }
        else if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), F("„{0}“ löschen?", "Delete “{0}”?", entry.Name), T("Die Liste mit ihren Produkten wird gelöscht. Verkauft wurde hier noch nichts.", "The list and its products are deleted. Nothing was sold here yet."),
                     T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        return await PageActions.RunAsync(message, () =>
        {
            ListService.Delete(entry.Key, name);
            return Task.CompletedTask;
        }, F("„{0}“ ist gelöscht.", "“{0}” is deleted.", entry.Name));
    }

    private static Control NameCell(ListEntry entry)
    {
        var name = DataTable<ListEntry>.TextCell(entry.Name, entry.List.IsActive ? null : "Mat.TextMuted", isStrong: true);
        return name;
    }

    private static string SharedText(ListEntry entry) => entry switch
    {
        { Connection.IsLocal: true } => "–",
        { IsOwner: false } => F("von {0}", "by {0}", entry.List.Owner.Name),
        { List.MemberCount: 0 } => T("nicht geteilt", "not shared"),
        { List.MemberCount: 1 } => T("mit 1 Person", "with 1 person"),
        _ => F("mit {0} Personen", "with {0} people", entry.List.MemberCount),
    };

    private static Control StateOf(ListEntry entry) => !entry.List.IsActive ? new StatePill(T("Archiviert", "Archived"), "archive", Tone.Muted)
        : ListService.Current?.Key == entry.Key ? new StatePill(T("An der Kasse", "At the till"), "check", Tone.Success)
        : new StatePill(T("Aktiv", "Active"), "circle", Tone.Info);

    private void Open(ListEntry entry)
    {
        if (!entry.List.IsActive)
        {
            Ui.MainOf(this)?.ShowListForm(entry.Key);
            return;
        }

        ListService.Open(entry.Key);
        Ui.MainOf(this)?.ShowTill();
    }

    private async Task DuplicateAsync(ListEntry entry)
    {
        if (await AskTextDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ duplizieren", "Duplicate “{0}”", entry.Name), T("Die Kopie hat dieselben Kategorien, Produkte und Bilder, aber keine Verkäufe. Sie gehört dir.", "The copy has the same categories, products and pictures, but no sales. It belongs to you."),
                T("Name der Kopie", "Name of the copy"), T("Duplizieren", "Duplicate"), initial: F("{0} (Kopie)", "{0} (copy)", entry.Name)) is not { } name)
        {
            return;
        }

        await PageActions.RunAsync(_frame.Message, () =>
        {
            var copy = ListService.Duplicate(entry.Key, name);
            _list.ChosenKey = copy.Key;
            return Task.CompletedTask;
        }, F("„{0}“ ist angelegt.", "“{0}” is created.", name));
        Refresh();
    }

    private void ShowTargets(ListEntry entry)
    {
        var targets = TransferService.Targets();
        if (targets.Count == 0)
        {
            Ui.MainOf(this)?.ShowConnect(T("Verbinde zuerst MatCloud oder einen Server, dann kannst du die Verkaufsliste dorthin übertragen.", "Connect MatCloud or a server first, then you can transfer the sale list there."));
            return;
        }

        var menu = new MenuFlyout();
        foreach (var target in targets)
        {
            var item = new MenuItem { Header = ConnectionService.NameOf(target), Icon = new MatIcon { Icon = ConnectPage.IconOf(target.Kind), Size = 16 } };
            item.Click += async (_, _) => await MoveAsync(entry, target);
            menu.Items.Add(item);
        }

        menu.ShowAt(_move);
    }

    internal async Task MoveAsync(ListEntry entry, Connection target)
    {
        var place = ConnectionService.NameOf(target);
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ nach {1} übertragen?", "Transfer “{0}” to {1}?", entry.Name, place),
                F("Produkte, Bilder, Verkäufe und Schichten ziehen um. Danach liegt die Verkaufsliste bei {0} (Konto {1}) und nicht mehr nur auf diesem Computer; du kannst sie dann teilen.",
                    "Products, pictures, sales and shifts move. Afterwards the sale list is at {0} (account {1}) and no longer only on this computer; you can share it then.", place, target.PersonName),
                T("Übertragen", "Transfer")))
        {
            return;
        }

        await PageActions.RunAsync(_frame.Message, async () =>
        {
            var moved = await TransferService.MoveAsync(entry.Key, target.Id);
            _list.ChosenKey = moved.Key;
        }, F("„{0}“ liegt jetzt bei {1}. Die Verkäufe werden im Hintergrund gesendet.", "“{0}” is at {1} now. The sales are sent in the background.", entry.Name, place));
        Refresh();
    }

    private async Task LeaveAsync(ListEntry entry)
    {
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ verlassen?", "Leave “{0}”?", entry.Name),
                F("Du siehst die Verkaufsliste danach nicht mehr. Deine Verkäufe bleiben bei {0}. Zurück kommst du nur, wenn sie wieder mit dir geteilt wird.",
                    "You no longer see the sale list then. Your sales stay with {0}. You only get back when it is shared with you again.", entry.List.Owner.Name), T("Verlassen", "Leave"), isDestructive: true))
        {
            await PageActions.RunAsync(_frame.Message, () => MemberService.LeaveAsync(entry.Key), F("Du hast „{0}“ verlassen.", "You left “{0}”.", entry.Name));
        }
    }

    private void UpdateActions()
    {
        var entry = _list.Table.SelectedItem;
        _open.IsEnabled = entry?.CanSell == true;
        _edit.IsEnabled = _duplicate.IsEnabled = entry is not null;
        ((IconLabel)_edit.Content!).Text = entry is { CanEdit: false } ? T("Ansehen", "View") : T("Bearbeiten", "Edit");
        _move.IsVisible = entry is { Connection.IsLocal: true };
        _archive.IsVisible = entry is { CanEdit: true };
        _archive.Content = new IconLabel { Icon = entry is { List.IsActive: false } ? "restore" : "archive", Text = entry is { List.IsActive: false } ? T("Wieder aktivieren", "Activate again") : T("Archivieren", "Archive") };
        _leave.IsVisible = entry is { CanLeave: true };
        _delete.IsVisible = entry is not null && AccessPolicy.May(entry, AccessPolicy.ListAction.Delete);
    }

    private void With(Action<ListEntry> action)
    {
        if (_list.Table.SelectedItem is { } entry)
        {
            action(entry);
        }
    }

    private async Task WithAsync(Func<ListEntry, Task> action)
    {
        if (_list.Table.SelectedItem is { } entry)
        {
            await action(entry);
        }
    }

    private void OnDataChanged(object? sender, DataChange change)
    {
        if (_refreshPosted || change is DataChange.Sales or DataChange.Refused)
        {
            return;
        }

        _refreshPosted = true;
        Ui.Post(() =>
        {
            _refreshPosted = false;
            Refresh();
        });
    }
}

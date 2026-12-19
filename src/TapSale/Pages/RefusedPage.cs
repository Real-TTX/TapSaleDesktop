using Avalonia.Controls;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Models;
using TapSale.Dialogs;

namespace TapSale.Pages;

/// <summary>
/// "Nicht übertragen": what a server did not take, with its reason. A sale is sent again (without its shift, when that is what was missing), exported, or – by the
/// person, after a question – removed; TapSale never drops one by itself. The entry stands in the menu only while there is something.
/// </summary>
internal sealed class RefusedPage : UserControl
{
    private readonly PageFrame _frame = new(T("Nicht übertragen", "Not transferred"),
        T("Ein Server hat das nicht angenommen. Ein Verkauf bleibt hier, bis du ihn erneut sendest oder entfernst; er zählt so lange nicht in der Auswertung.",
            "A server did not take this. A sale stays here until you send it again or remove it; until then it does not count in the report."));
    private readonly EntryList<RefusedEntry> _list;
    private readonly Button _send = Ui.Button("upload", T("Erneut senden", "Send again"), "MatButton.Primary");
    private readonly Button _sendWithoutShift = Ui.Button("clock", T("Ohne Schicht senden", "Send without shift"));
    private readonly Button _sendAll = Ui.Button("refresh", T("Alle erneut senden", "Send all again"));
    private readonly Button _remove = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Danger");
    private readonly Button _export = Ui.Button("download", T("CSV exportieren", "Export CSV"));
    private readonly InfoBar _reason = new() { Margin = new Avalonia.Thickness(0, 12, 0, 0) };
    private bool _refreshPosted;

    public RefusedPage()
    {
        _list = new EntryList<RefusedEntry>(T("Suchen", "Search"), T("Nicht übertragen", "Not transferred"), RefusedService.List,
            (entry, search) => EntryList<RefusedEntry>.Has(What(entry), search) || EntryList<RefusedEntry>.Has(entry.ListName, search) || EntryList<RefusedEntry>.Has(entry.Message, search),
            entry => (entry.ConnectionId, entry.Id, entry.Kind));
        _list.Table
            .AddColumn(T("Zeit", "Time"), "150", entry => DataTable<RefusedEntry>.TextCell(Formats.When(entry.Sale?.SoldAt ?? entry.RefusedAt)))
            .AddColumn(T("Was", "What"), "2*", entry => DataTable<RefusedEntry>.TextCell(What(entry)))
            .AddColumn(T("Verkaufsliste", "Sale list"), "1.2*", entry => DataTable<RefusedEntry>.TextCell(entry.ListName.Length > 0 ? entry.ListName : "–", "Mat.TextMuted"))
            .AddColumn(T("Grund", "Reason"), "2.6*", entry => DataTable<RefusedEntry>.TextCell(entry.Message))
            .AddColumn(T("Betrag", "Amount"), "100", entry => DataTable<RefusedEntry>.TextCell(entry.Sale is { } sale ? Formats.Amount(sale.TotalCents, Currencies.Of(entry.Currency)) : "", isStrong: true), alignRight: true);
        _list.Table.EmptyText = T("Alles ist übertragen.", "Everything is transferred.");
        _list.Table.SelectionChanged += (_, _) => UpdateActions();
        _list.Toolbar.Changed += (_, _) => UpdateActions();
        _send.Click += async (_, _) => await SendAsync(withoutShift: false);
        _sendWithoutShift.Click += async (_, _) => await SendAsync(withoutShift: true);
        _sendAll.Click += async (_, _) =>
        {
            var sales = _list.Matching.Where(entry => entry.IsSale).ToList();
            await PageActions.RunAsync(_frame.Message, () =>
            {
                sales.ForEach(entry => RefusedService.SendAgain(entry));
                return Task.CompletedTask;
            }, sales.Count == 1 ? T("Der Verkauf wird erneut gesendet.", "The sale is sent again.") : F("{0} Verkäufe werden erneut gesendet.", "{0} sales are sent again.", sales.Count));
        };
        _remove.Click += async (_, _) => await RemoveAsync();
        _export.Click += async (_, _) =>
        {
            if (await FilePicker.SaveAsync(this, T("Nicht übertragene Verkäufe exportieren", "Export the sales that were not transferred"), T("TapSale nicht übertragen.csv", "TapSale not transferred.csv"), T("CSV-Tabelle", "CSV table"), ".csv") is { } file)
            {
                await PageActions.RunAsync(_frame.Message, () => File.WriteAllBytesAsync(file, RefusedService.ExportCsv(_list.Matching)), F("Gespeichert: {0}", "Saved: {0}", Path.GetFileName(file)));
            }
        };
        ActionBar.SetSeparated(_remove, true);
        _frame.AddHeaderButton(_export);
        _frame.SetToolbar(_list.Toolbar);
        _frame.Body = new DockPanel { Children = { Ui.Docked(_reason, Dock.Bottom), _list.Table } };
        _frame.SetFooter(new ActionBar { Children = { _send, _sendWithoutShift, _sendAll, _remove } }, _list.Pager);
        Content = _frame;
        Ui.WhileShown(this, () => DataEvents.Changed += OnDataChanged, () => DataEvents.Changed -= OnDataChanged, Refresh);
    }

    internal DataTable<RefusedEntry> Table => _list.Table;

    internal Button SendButton => _send;

    internal Button SendWithoutShiftButton => _sendWithoutShift;

    internal Button RemoveButton => _remove;

    internal Button ExportButton => _export;

    internal InfoBar Message => _frame.Message;

    public void Refresh()
    {
        _list.Refresh();
        UpdateActions();
    }

    private static string What(RefusedEntry entry) => entry.Sale is { } sale ? SalesPage.LinesOf(sale) : entry.Subject;

    private async Task SendAsync(bool withoutShift)
    {
        if (_list.Table.SelectedItem is { IsSale: true } entry)
        {
            await PageActions.RunAsync(_frame.Message, () =>
            {
                RefusedService.SendAgain(entry, withoutShift);
                return Task.CompletedTask;
            }, T("Der Verkauf wird erneut gesendet.", "The sale is sent again."));
        }
    }

    private async Task RemoveAsync()
    {
        if (_list.Table.SelectedItem is not { } entry)
        {
            return;
        }

        if (entry.Sale is { } sale && !await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Verkauf endgültig entfernen?", "Remove the sale for good?"),
                F("{0} für {1}: Dieser Verkauf ist bei keinem Server. Nach dem Entfernen gibt es ihn nicht mehr.", "{0} for {1}: no server has this sale. Once removed it is gone.", What(entry), Formats.Amount(sale.TotalCents, Currencies.Of(entry.Currency))),
                T("Entfernen", "Remove"), isDestructive: true))
        {
            return;
        }

        RefusedService.Remove(entry);
    }

    private void UpdateActions()
    {
        var entry = _list.Table.SelectedItem;
        if (entry is null)
        {
            _reason.Hide();
        }
        else
        {
            // the whole sentence: a table cuts it
            _reason.Show(entry.Message, InfoSeverity.Warning);
        }

        _send.IsEnabled = entry is { IsSale: true };
        _sendWithoutShift.IsVisible = entry is { Sale.ShiftId: not null, Error: SaleErrors.ShiftUnknown };
        var sales = _list.Matching.Count(item => item.IsSale);
        _sendAll.IsVisible = sales > 1;
        _export.IsEnabled = sales > 0;
        _remove.IsEnabled = entry is not null;
    }

    private void OnDataChanged(object? sender, DataChange change)
    {
        if (_refreshPosted || change is DataChange.Lists)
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

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Models;
using TapSale.Dialogs;

namespace TapSale.Pages;

/// <summary>
/// A sale list in tabs: Allgemein (name, where it lives, how the till shows the categories), Produkte and Kategorien (each a table whose rows are dragged into
/// their order) and Teilen (the people). Who may not change the list sees the same, without the buttons.
/// </summary>
internal sealed class ListForm : UserControl
{
    public const string GeneralTab = "general", ProductsTab = "products", CategoriesTab = "categories", ReceiptTab = "receipt", ShareTab = "share";

    private readonly PageFrame _frame = new(T("Neue Verkaufsliste", "New sale list"));
    private readonly FormFields _fields = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _generalTab = new() { Header = T("Allgemein", "General") };
    private readonly TabItem _productsTab = new() { Header = T("Produkte", "Products") };
    private readonly TabItem _categoriesTab = new() { Header = T("Kategorien", "Categories") };
    private readonly TabItem _receiptTab = new() { Header = T("Beleg", "Receipt") };
    private readonly TabItem _shareTab = new() { Header = T("Teilen", "Share") };
    private readonly TextBox _header = Lines();
    private readonly TextBox _footer = Lines();
    private readonly TextBlock _receiptNote = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    private readonly PaperView _paper = new();
    private readonly TextBox _name = new() { MaxLength = Limits.ListName };
    private readonly ComboBox _connection = new() { MinWidth = 320 };
    private readonly MatFormField _connectionField;
    private readonly ComboBox _currency = new() { MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left, IsTextSearchEnabled = true };
    private readonly MatFormField _currencyField;
    private readonly StackPanel _fiscal = new() { Spacing = 8, Margin = new Thickness(0, 0, 0, 14) };
    private readonly TextBlock _fiscalText = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _fiscalOpen = Ui.Button("external", T("Im Browser öffnen", "Open in the browser"));
    private readonly ChoiceCards _mode = new(T("Kategorien an der Kasse", "Categories at the till"),
    [
        new CardChoice("filter", "filter", T("Filter", "Filter"), T("Alle Produkte auf einmal, die Kategorien als Knöpfe darüber.", "All products at once, the categories as buttons above them.")),
        new CardChoice("sections", "list", T("Abschnitte", "Sections"), T("Jede Kategorie mit ihren Produkten untereinander.", "Every category with its products, one below the other.")),
        new CardChoice("drilldown", "folder-open", T("Nacheinander", "Step by step"), T("Erst die Kategorien, dann die Produkte der gewählten.", "First the categories, then the products of the chosen one.")),
    ]);
    private readonly DataTable<Product> _products = new(T("Produkte", "Products")) { CanReorder = true };
    private readonly DataTable<Category> _categories = new(T("Kategorien", "Categories")) { CanReorder = true };
    private readonly CheckBox _archivedProducts = new() { Content = T("Archivierte zeigen", "Show archived"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _addProduct = Ui.Button("plus", T("Neues Produkt", "New product"), "MatButton.Primary");
    private readonly Button _editProduct = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _archiveProduct = Ui.Button("archive", "");
    private readonly Button _deleteProduct = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private readonly Button _addCategory = Ui.Button("plus", T("Neue Kategorie", "New category"), "MatButton.Primary");
    private readonly Button _editCategory = Ui.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _deleteCategory = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private readonly MembersPanel _members = new();
    private readonly Button _save = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private readonly ActionBar _generalActions;
    private ListKey? _key;
    private IReadOnlyList<Connection> _connections = [];
    private IReadOnlyList<Currency> _choices = [];
    private bool _refreshPosted;

    public ListForm()
    {
        AutomationProperties.SetName(_name, T("Name", "Name"));
        AutomationProperties.SetName(_connection, T("Ort", "Place"));
        _connectionField = _fields.Add("Connection", T("Ort", "Place"), _connection, T("Auf „Dieser Computer“ bleibt sie nur hier. In MatCloud oder auf einem Server haben auch deine anderen Geräte die Liste, und du kannst sie teilen.",
            "A list on “This computer” stays here only. In MatCloud or on a server your other devices have the list too, and you can share it."), _generalTab);
        _connection.HorizontalAlignment = HorizontalAlignment.Left;
        _connection.SelectionChanged += (_, _) => ShowCurrencies();
        AutomationProperties.SetName(_currency, T("Währung", "Currency"));
        _currencyField = _fields.Add(nameof(SaleList.Currency), T("Währung", "Currency"), _currency, "", _generalTab);
        _currency.SelectionChanged += (_, _) => _wanted = _isFilling ? _wanted : ChosenCurrency ?? _wanted;
        _fiscal.Children.Add(FormFields.Section(T("TSE und Finanzamt", "TSE and tax office")));
        _fiscal.Children.Add(_fiscalText.Themed("MatText.Muted"));
        _fiscalOpen.HorizontalAlignment = HorizontalAlignment.Left;
        _fiscalOpen.Click += (_, _) =>
        {
            if (_key is { } key && ListService.Find(key) is { } entry)
            {
                Ui.OpenExternal(ConnectionService.FiscalPageOf(entry.Connection));
            }
        };
        _fiscal.Children.Add(_fiscalOpen);
        _save.Click += (_, _) => Save();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_key is { } key && ListService.Find(key) is { } entry && await ListsPage.DeleteAsync(this, _frame.Message, entry))
            {
                Ui.MainOf(this)?.ShowLists();
                Ui.MainOf(this)?.ShowInfo(F("„{0}“ ist gelöscht.", "“{0}” is deleted.", entry.Name), InfoSeverity.Success);
            }
        };
        _generalActions = PageFrame.FormActions(_save, _back, _delete);
        _generalTab.Content = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(SaleList.Name), T("Name", "Name"), _name, T("z. B. „Sommerfest 2026“ oder „Vereinsheim“.", "e.g. “Summer fair 2026” or “Club house”."), _generalTab),
                _connectionField,
                _currencyField,
                _fields.Add(nameof(SaleList.CategoryDisplayMode), T("Kategorien an der Kasse", "Categories at the till"), _mode, tab: _generalTab),
                _fiscal,
            },
        }, 860);

        _products
            .AddColumn("", "34", _ => Handle())
            .AddColumn("", "48", product => _key is { } key ? ProductParts.Mark(key, product, 34) : new Panel())
            .AddColumn(T("Produkt", "Product"), "2*", product => DataTable<Product>.TextCell(product.Name, product.IsActive ? null : "Mat.TextMuted", isStrong: true))
            .AddColumn(T("Kategorie", "Category"), "1.3*", product => DataTable<Product>.TextCell(CategoryName(product), "Mat.TextMuted"))
            .AddColumn(T("Art", "Kind"), "140", product => DataTable<Product>.TextCell(DomainTexts.Kind(product.Kind, MatLanguage.Code), "Mat.TextMuted"))
            .AddColumn(T("Zustand", "State"), "130", product => product.IsActive ? new StatePill(T("Im Verkauf", "On sale"), "check", Tone.Success) : new StatePill(T("Archiviert", "Archived"), "archive", Tone.Muted))
            .AddColumn(T("Preis", "Price"), "100", product => DataTable<Product>.TextCell(ProductParts.Price(product, Currencies.Of(List?.Currency)), isStrong: true), alignRight: true);
        _products.EmptyText = T("Noch keine Produkte.", "No products yet.");
        _products.SelectionChanged += (_, _) => UpdateActions();
        _products.ItemActivated += (_, product) => Ui.MainOf(this)?.ShowProductForm(_key!.Value, product.Id);
        _products.ItemMoved += async (_, move) => await PageActions.RunAsync(_frame.Message, () =>
        {
            ListService.Reorder(_key!.Value, null, Moved(_products.List.Items.OfType<Product>().Select(product => product.Id), move.Item.Id, move.Index));
            Refresh();
            return Task.CompletedTask;
        });
        _addProduct.Click += (_, _) => Ui.MainOf(this)?.ShowProductForm(_key!.Value, null);
        _editProduct.Click += (_, _) =>
        {
            if (_products.SelectedItem is { } product)
            {
                Ui.MainOf(this)?.ShowProductForm(_key!.Value, product.Id);
            }
        };
        _archiveProduct.Click += async (_, _) =>
        {
            if (_products.SelectedItem is { } product)
            {
                await PageActions.RunAsync(_frame.Message, () =>
                {
                    ListService.SetProductArchived(_key!.Value, product.Id, product.IsActive);
                    return Task.CompletedTask;
                }, product.IsActive ? F("„{0}“ ist archiviert und steht nicht mehr an der Kasse.", "“{0}” is archived and no longer at the till.", product.Name) : F("„{0}“ ist wieder im Verkauf.", "“{0}” is on sale again.", product.Name));
            }
        };
        _deleteProduct.Click += async (_, _) =>
        {
            if (_products.SelectedItem is { } product && await ProductForm.DeleteAsync(this, _frame.Message, _key!.Value, product))
            {
                Refresh();
            }
        };
        _archivedProducts.IsCheckedChanged += (_, _) => Refresh();
        ActionBar.SetSeparated(_deleteProduct, true);
        _productsTab.Content = TableTab(_products, new ActionBar { Children = { _addProduct, _editProduct, _archiveProduct, _deleteProduct } }, _archivedProducts);

        _categories
            .AddColumn("", "34", _ => Handle())
            .AddColumn("", "48", category => ProductParts.Mark(category.Color, category.Icon, 34))
            .AddColumn(T("Kategorie", "Category"), "2*", category => DataTable<Category>.TextCell(category.Name, category.IsActive ? null : "Mat.TextMuted", isStrong: true))
            .AddColumn(T("Zustand", "State"), "130", category => category.IsActive ? new StatePill(T("Sichtbar", "Shown"), "eye", Tone.Success) : new StatePill(T("Ausgeblendet", "Hidden"), "eye-off", Tone.Muted))
            .AddColumn(T("Produkte", "Products"), "100", category => DataTable<Category>.TextCell(Formats.Count(List?.Products.Count(product => product.CategoryId == category.Id && product.IsActive) ?? 0)), alignRight: true);
        _categories.EmptyText = T("Noch keine Kategorien. Mit wenigen Produkten braucht es keine.", "No categories yet. With few products you need none.");
        _categories.SelectionChanged += (_, _) => UpdateActions();
        _categories.ItemActivated += (_, category) => Ui.MainOf(this)?.ShowCategoryForm(_key!.Value, category.Id);
        _categories.ItemMoved += async (_, move) => await PageActions.RunAsync(_frame.Message, () =>
        {
            ListService.Reorder(_key!.Value, Moved(_categories.List.Items.OfType<Category>().Select(category => category.Id), move.Item.Id, move.Index), null);
            Refresh();
            return Task.CompletedTask;
        });
        _addCategory.Click += (_, _) => Ui.MainOf(this)?.ShowCategoryForm(_key!.Value, null);
        _editCategory.Click += (_, _) =>
        {
            if (_categories.SelectedItem is { } category)
            {
                Ui.MainOf(this)?.ShowCategoryForm(_key!.Value, category.Id);
            }
        };
        _deleteCategory.Click += async (_, _) =>
        {
            if (_categories.SelectedItem is { } category && await CategoryForm.DeleteAsync(this, _frame.Message, _key!.Value, category))
            {
                Refresh();
            }
        };
        ActionBar.SetSeparated(_deleteCategory, true);
        _categoriesTab.Content = TableTab(_categories, new ActionBar { Children = { _addCategory, _editCategory, _deleteCategory } }, null);
        _shareTab.Content = _members;
        AutomationProperties.SetName(_header, T("Oben auf dem Beleg", "At the top of the receipt"));
        AutomationProperties.SetName(_footer, T("Unten auf dem Beleg", "At the bottom of the receipt"));
        _header.TextChanged += (_, _) => ShowPaper();
        _footer.TextChanged += (_, _) => ShowPaper();
        _receiptTab.Content = ReceiptTabContent();

        foreach (var tab in new[] { _generalTab, _productsTab, _categoriesTab, _receiptTab, _shareTab })
        {
            _tabs.Items.Add(tab);
        }

        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == _tabs)
            {
                ShowFooter();
            }
        };
        _frame.Body = _tabs;
        _frame.SetFooter(_generalActions);
        Content = _frame;
        Ui.WhileShown(this, () => DataEvents.Changed += OnDataChanged, () => DataEvents.Changed -= OnDataChanged, Refresh);
    }

    internal TextBox NameBox => _name;

    internal ComboBox ConnectionBox => _connection;

    internal ComboBox CurrencyBox => _currency;

    internal string CurrencyNote => _currencyField.Hint ?? "";

    internal ChoiceCards ModeCards => _mode;

    internal TextBox HeaderBox => _header;

    internal TextBox FooterBox => _footer;

    internal Button SaveButton => _save;

    internal Button AddProductButton => _addProduct;

    internal Button AddCategoryButton => _addCategory;

    internal Button ArchiveProductButton => _archiveProduct;

    internal DataTable<Product> ProductTable => _products;

    internal DataTable<Category> CategoryTable => _categories;

    /// <summary>What the form says about the security device; empty: nothing (tests).</summary>
    internal string FiscalNote => _fiscal.IsVisible ? _fiscalText.Text ?? "" : "";

    /// <summary>For the pictures.</summary>
    internal void ScrollToFiscal()
    {
        UpdateLayout();
        _fiscal.BringIntoView();
    }

    internal Button FiscalButton => _fiscalOpen;

    internal MembersPanel Members => _members;

    internal TabControl Tabs => _tabs;

    internal InfoBar Message => _frame.Message;

    internal FormFields Fields => _fields;

    internal ListKey? Key => _key;

    /// <summary>A row is in the hand: Esc puts it back instead of leaving the page.</summary>
    internal bool IsDragging => _products.IsDragging || _categories.IsDragging;

    private SaleList? List => _key is { } key ? ListService.Find(key)?.List : null;

    /// <summary>Shows a list (null: a new one) on a tab.</summary>
    public void Load(ListKey? key, string tab = GeneralTab)
    {
        _key = key;
        _fields.Clear();
        _frame.Message.Hide();
        var entry = key is { } known ? ListService.Find(known) : null;
        _connections = [.. ConnectionService.List().Where(connection => AccessPolicy.IsConnectionAllowed(connection.Kind))];
        _connection.ItemsSource = _connections.Select(connection => connection.IsLocal ? ConnectionService.NameOf(connection) : $"{ConnectionService.NameOf(connection)} – {connection.PersonName}").ToList();
        // a new list is at a place with an account when there is one
        var place = entry?.Connection.Id ?? (ListService.Current?.Connection ?? _connections.FirstOrDefault(connection => !connection.IsLocal) ?? _connections.FirstOrDefault())?.Id;
        _connection.SelectedIndex = _connections.ToList().FindIndex(connection => connection.Id == place);
        _connection.IsEnabled = entry is null;
        _wanted = entry?.Currency.Code ?? ListService.CurrencyForNew().Code;
        ShowCurrencies();
        _name.Text = entry?.Name ?? "";
        _mode.SelectedKey = (entry?.List.CategoryDisplayMode ?? CategoryDisplayMode.Filter).ToString().ToLowerInvariant();
        _tabs.SelectedItem = tab switch { ProductsTab => _productsTab, CategoriesTab => _categoriesTab, ReceiptTab => _receiptTab, ShareTab => _shareTab, _ => _generalTab };
        _header.Text = entry?.List.ReceiptHeader ?? "";
        _footer.Text = entry?.List.ReceiptFooter ?? "";
        _members.Load(key);
        Refresh();
        ShowFooter();
    }

    public void SelectTab(string tab) => Load(_key, tab);

    /// <summary>The currency the form shows or would show, also while a place is chosen that knows only the euro.</summary>
    private string _wanted = Currencies.Default;

    private bool _isFilling;

    /// <summary>The currencies the list can have (a new one: those of its place), by their code.</summary>
    private void ShowCurrencies()
    {
        var place = _connection.SelectedIndex >= 0 && _connection.SelectedIndex < _connections.Count ? _connections[_connection.SelectedIndex] : null;
        var canChoose = place?.CanCurrency != false;
        _choices = _key is { } key ? ListService.CurrenciesOf(key) : canChoose ? Currencies.All : [Currencies.Of(null)];
        _isFilling = true;
        _currency.ItemsSource = _choices.Select(currency => $"{currency.Code} – {currency.Name(MatLanguage.Code)}").ToList();
        _currency.SelectedIndex = Math.Max(0, _choices.ToList().FindIndex(currency => currency.Code == _wanted));
        _isFilling = false;
        _currency.IsEnabled = _choices.Count > 1 && (_key is not { } known || ListService.Find(known)?.CanEdit == true);
        _currencyField.Hint = !canChoose ? T("Dieser Server kennt nur Euro. Für andere Währungen braucht er ein Update.", "This server only knows the euro. It needs an update for other currencies.")
            : _key is { } fiscal && ListService.Find(fiscal)?.IsFiscal == true ? T("Mit TSE geht nur der Euro.", "With the TSE only the euro is possible.")
            : _choices.Count > 1 ? T("Aller Preise und Verkäufe dieser Liste. Nach dem ersten Verkauf bleibt sie.", "Of every price and sale of this list. It stays once something was sold.")
            : T("Sie bleibt, weil hier schon verkauft oder gezählt wurde. Eine andere Währung braucht eine eigene Liste.", "It stays, because something was sold or counted here. Another currency needs a list of its own.");
    }

    private string? ChosenCurrency => _currency.SelectedIndex >= 0 && _currency.SelectedIndex < _choices.Count ? _choices[_currency.SelectedIndex].Code : null;

    /// <summary>The tables and what may be done, again from the store (the text a person is writing stays).</summary>
    private void Refresh()
    {
        var entry = _key is { } key ? ListService.Find(key) : null;
        if (_key is not null && entry is null)
        {
            _frame.Message.Show(T("Diese Verkaufsliste gibt es für dich nicht mehr.", "This sale list is no longer there for you."), InfoSeverity.Warning);
            _save.IsEnabled = false;
            return;
        }

        var canEdit = entry?.CanEdit ?? true;
        _frame.TitleText.Text = entry?.Name ?? T("Neue Verkaufsliste", "New sale list");
        _frame.Subtitle = entry is null ? T("Gib ihr einen Namen. Danach legst du die Produkte an.", "Give it a name. Then you add the products.")
            : $"{ConnectionService.NameOf(entry.Connection)} · {DomainTexts.Role(entry.List.Role, MatLanguage.Code)}{(entry.List.IsActive ? "" : $" · {T("archiviert", "archived")}")}";
        _productsTab.IsEnabled = _categoriesTab.IsEnabled = _receiptTab.IsEnabled = _shareTab.IsEnabled = entry is not null;
        _name.IsEnabled = _mode.IsEnabled = _save.IsEnabled = canEdit;
        _fiscal.IsVisible = entry is not null && (entry.IsFiscal || (entry.IsOwner && entry.Connection.Can("tse") && entry.List.Currency == FiscalRules.Currency));
        _fiscalOpen.IsVisible = entry?.IsOwner == true;
        _fiscalText.Text = entry is not { IsFiscal: true }
            ? T("Für Einnahmen in Deutschland, die für die Steuer aufgezeichnet werden, kann die Liste eine zertifizierte TSE nutzen. Eingerichtet wird sie im Browser.", "For takings in Germany that have to be recorded for tax, the list can use a certified security device (TSE). It is set up in the browser.")
            : entry.IsOwner ? T("Mit TSE: Jeder Verkauf dieser Liste wird signiert. Kassen, Abschlüsse und der Export fürs Finanzamt stehen im Browser.", "With TSE: every sale of this list is signed. Tills, closings and the export for the tax office are in the browser.")
            : T("Mit TSE: Jeder Verkauf dieser Liste wird von der TSE des Eigentümers signiert.", "With TSE: every sale of this list is signed by the security device of its owner.");
        var canReceipt = entry?.Connection.CanReceipt != false;
        _header.IsEnabled = _footer.IsEnabled = canEdit && canReceipt;
        _receiptNote.Text = canReceipt
            ? T("Den Beleg druckst du an der Kasse oder bei einem Verkauf. Den Drucker wählst du in den Einstellungen unter „Belege“.", "You print the receipt at the till or at a sale. The printer is chosen in the settings under “Receipts”.")
            : ListService.WhyLocked(entry!.Connection);
        ShowPaper();
        _delete.IsVisible = entry is not null && AccessPolicy.May(entry, AccessPolicy.ListAction.Delete);
        _products.CanReorder = _categories.CanReorder = entry is not null && canEdit;
        if (entry is not null)
        {
            _products.SetItems(ListService.ProductsOf(entry.List, _archivedProducts.IsChecked == true), product => product.Id);
            _categories.SetItems(ListService.CategoriesOf(entry.List, withArchived: true), category => category.Id);
            _archivedProducts.IsVisible = entry.List.Products.Any(product => !product.IsActive);
        }

        UpdateActions();
    }

    private void UpdateActions()
    {
        var canEdit = _key is { } key && ListService.Find(key)?.CanEdit == true;
        var product = _products.SelectedItem;
        _addProduct.IsVisible = _archiveProduct.IsVisible = _addCategory.IsVisible = canEdit;
        _editProduct.IsVisible = _editCategory.IsVisible = canEdit;
        _editProduct.IsEnabled = _archiveProduct.IsEnabled = product is not null;
        _archiveProduct.Content = new IconLabel { Icon = product is { IsActive: false } ? "restore" : "archive", Text = product is { IsActive: false } ? T("Wieder verkaufen", "Sell again") : T("Archivieren", "Archive") };
        _deleteProduct.IsVisible = canEdit && !AccessPolicy.IsDeleteDisabled && product is not null && !ListService.WasSold(_key!.Value, product.Id);
        _editCategory.IsEnabled = _categories.SelectedItem is not null;
        _deleteCategory.IsVisible = canEdit && !AccessPolicy.IsDeleteDisabled;
        _deleteCategory.IsEnabled = _categories.SelectedItem is not null;
    }

    private void ShowFooter() => _generalActions.IsVisible = _tabs.SelectedItem == _generalTab || _tabs.SelectedItem == _receiptTab;

    private void Save()
    {
        _fields.Clear();
        _frame.Message.Hide();
        var mode = Enum.Parse<CategoryDisplayMode>(_mode.SelectedKey ?? nameof(CategoryDisplayMode.Filter), ignoreCase: true);
        try
        {
            if (_key is { } key)
            {
                ListService.Update(key, _name.Text ?? "", mode, ListService.Get(key).List.IsActive, ChosenCurrency, ListService.Get(key).Connection.CanReceipt ? Texts : null);
                _wanted = ListService.Get(key).List.Currency;
                ShowCurrencies();
                _frame.Message.Show(T("Gespeichert.", "Saved."), InfoSeverity.Success);
                return;
            }

            if (_connection.SelectedIndex < 0)
            {
                throw new BusinessException(T("Bitte einen Ort wählen.", "Please choose a place."), "Connection");
            }

            var made = ListService.Create(_connections[_connection.SelectedIndex].Id, _name.Text ?? "", mode, ChosenCurrency);
            ListService.Open(made.Key);
            Load(made.Key, ProductsTab);
            _frame.Message.Show(F("„{0}“ ist angelegt. Jetzt die Produkte.", "“{0}” is created. Now the products.", made.Name), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }

    /// <summary>A field for the lines of a receipt.</summary>
    private static TextBox Lines() => new() { AcceptsReturn = true, Height = 104, MaxLength = Limits.ReceiptText, TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top };

    private ReceiptTexts Texts => new(_header.Text, _footer.Text);

    private ScrollViewer ReceiptTabContent()
    {
        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _receiptNote.Themed("MatText.Muted"),
                _fields.Add(nameof(SaleList.ReceiptHeader), T("Oben auf dem Beleg", "At the top"), _header, T("Wer verkauft: Name, Anschrift, Steuernummer. Je eine Zeile. Leer: der Name der Liste.", "Who sells: name, address, tax number. One line each. Empty: the name of the list."), _receiptTab),
                _fields.Add(nameof(SaleList.ReceiptFooter), T("Unten auf dem Beleg", "At the bottom"), _footer, T("Zum Beispiel „Danke für deinen Besuch!“.", "For example “Thank you for coming!”."), _receiptTab),
            },
        };
        var side = new StackPanel { Spacing = 10, Children = { new TextBlock { Text = T("So sieht der Beleg aus", "How the receipt looks") }.Themed("MatText.Muted"), _paper } };
        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star) { MaxWidth = 620 }, new ColumnDefinition(36, GridUnitType.Pixel), new ColumnDefinition(GridLength.Auto)], Margin = new Thickness(0, 14, 14, 14), Children = { form, Ui.Cell(side, 0, 2) } },
        };
    }

    /// <summary>The paper with the texts as they are typed.</summary>
    private void ShowPaper()
    {
        if (_key is { } key && ListService.Find(key) is { } entry)
        {
            _paper.Show(PrintService.PreviewRows(entry, Texts));
        }
    }

    private string CategoryName(Product product) => product.CategoryId is { } id ? List?.Categories.FirstOrDefault(category => category.Id == id)?.Name ?? "–" : "–";

    private static List<Guid> Moved(IEnumerable<Guid> ids, Guid moved, int index)
    {
        var order = ids.Where(id => id != moved).ToList();
        order.Insert(Math.Clamp(index, 0, order.Count), moved);
        return order;
    }

    private Control Handle() => new MatIcon { Icon = "menu", Size = 16, IsVisible = _products.CanReorder }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");

    private Control TableTab(Control table, ActionBar actions, Control? option)
    {
        var back = Ui.Button("back", T("Zurück", "Back"));
        back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        actions.Children.Insert(Math.Min(1, actions.Children.Count), back);
        var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (option is not null)
        {
            foot.Children.Add(Ui.Docked(option, Dock.Right));
        }

        foot.Children.Add(actions);
        var hint = new TextBlock { Text = F("Zum Sortieren eine Zeile ziehen, oder {0}+↑/↓.", "Drag a row to sort, or {0}+↑/↓.", OperatingSystem.IsMacOS() ? "⌥" : "Alt"), Margin = new Thickness(0, 12, 0, 8) }.Themed("MatText.Muted");
        return new DockPanel { Children = { Ui.Docked(hint, Dock.Top), Ui.Docked(foot, Dock.Bottom), table } };
    }

    private void OnDataChanged(object? sender, DataChange change)
    {
        if (_refreshPosted || change is DataChange.Refused)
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

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Infrastructure;
using TapSale.Core.Models;
using TapSale.Dialogs;

namespace TapSale.Pages;

/// <summary>
/// "Kasse": at the left the products of the open list – tiles or lines, the categories as filter, as sections or one after the other, and the search –, at the
/// right the order with its total and "Kassieren". Made for a finger and for the keyboard (Einstellungen › Kasse lists the keys). Selling writes to this
/// computer only, so it works the same without a network.
/// </summary>
internal sealed class TillPage : UserControl
{
    /// <summary>With less room the search and the categories do not fit beside each other.</summary>
    private const double NarrowBar = 520;

    private static readonly Guid NoCategory = new("00000000-0000-0000-0000-000000000001");

    private readonly OverlayHost _overlay;
    private readonly Dictionary<ListKey, Cart> _carts = [];
    private readonly Dictionary<Guid, List<ProductTile>> _tiles = [];
    private readonly StackPanel _products = new() { Spacing = 18 };
    private readonly ScrollViewer _productScroll;
    private readonly WrapPanel _chips = new() { ItemSpacing = 8, LineSpacing = 8 };
    private readonly StackPanel _lines = new() { Spacing = 8 };
    private readonly ScrollViewer _lineScroll;
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _total = new() { FontSize = MatTokens.Type.Fs3xl, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _shiftText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly MatIcon _shiftIcon = new() { Icon = "clock", Size = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly IconLabel _payLabel = new() { Icon = "calculator", IconSize = 22 };
    private readonly Border _orderEmpty = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20) };
    private readonly Grid _bar = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), Margin = new Thickness(0, 0, 0, 14) };
    private readonly DockPanel _fullScreenBar = new() { Margin = new Thickness(0, 0, 0, 14), IsVisible = false };
    private readonly TextBlock _fullScreenTitle = new() { FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _clock = new() { FontSize = MatTokens.Type.FsLg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private ListEntry? _list;
    private Guid? _category;
    private Sale? _lastSale;
    private Product? _lastTapped;
    private bool _refreshPosted;
    private string _shown = "";

    public TillPage()
    {
        this.Use(BackgroundProperty, "Mat.Bg");
        _productScroll = new ScrollViewer { Content = new Border { Child = _products, Padding = new Thickness(2, 2, 14, 20) }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _lineScroll = new ScrollViewer { Content = new Border { Child = _lines, Padding = new Thickness(0, 0, 4, 0) }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        SearchBox = new TextBox { Width = 220, Watermark = T("Produkt suchen", "Search product"), VerticalAlignment = VerticalAlignment.Top };
        SearchBox.Themed("MatSearchBox");
        AutomationProperties.SetName(SearchBox, T("Produkt suchen", "Search product"));
        ToolTip.SetTip(SearchBox, $"{T("Produkt suchen", "Search product")} ({Ui.CommandKey.Name}+F)");
        SearchBox.TextChanged += (_, _) => ShowProducts();

        ViewButton = ProductParts.IconButton("list", T("Als Liste", "As a list"), null, 18);
        ViewButton.Click += (_, _) => SettingsService.Remember(settings => settings with { TillView = settings.TillView == TillView.Tiles ? TillView.List : TillView.Tiles });
        FullScreenButton = ProductParts.IconButton("monitor", T("Vollbild", "Full screen"), "F11", 18);
        FullScreenButton.Click += (_, _) => Ui.MainOf(this)?.ToggleFullScreen();
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, 0, 14, 0), Children = { SearchBox, ViewButton, FullScreenButton } };
        _bar.Children.Add(_chips);
        _bar.Children.Add(Ui.Cell(tools, 0, 1));
        _bar.SizeChanged += (_, e) =>
        {
            // in a narrow window the categories go under the search instead of beside it
            var isNarrow = e.NewSize.Width < NarrowBar;
            Grid.SetRow(_chips, isNarrow ? 1 : 0);
            Grid.SetColumnSpan(_chips, isNarrow ? 2 : 1);
            _chips.Margin = isNarrow ? new Thickness(0, 10, 14, 0) : default;
            Grid.SetColumn(tools, isNarrow ? 0 : 1);
            Grid.SetColumnSpan(tools, isNarrow ? 2 : 1);
            tools.Margin = new Thickness(isNarrow ? 0 : 14, 0, 14, 0);
        };

        var leave = new Button { Content = new IconLabel { Icon = "monitor", Text = T("Vollbild beenden", "Leave full screen") }, Margin = new Thickness(0, 0, 14, 0) };
        ToolTip.SetTip(leave, "F11, Esc");
        leave.Click += (_, _) => Ui.MainOf(this)?.ToggleFullScreen();
        _fullScreenBar.Children.Add(Ui.Docked(leave, Dock.Right));
        _fullScreenBar.Children.Add(Ui.Docked(_clock, Dock.Right));
        _fullScreenBar.Children.Add(_fullScreenTitle);

        var products = new DockPanel { Margin = new Thickness(22, 18, 4, 0), Children = { Ui.Docked(_fullScreenBar, Dock.Top), Ui.Docked(Message, Dock.Top), Ui.Docked(_bar, Dock.Top), _productScroll } };
        Message.Margin = new Thickness(0, 0, 14, 12);
        _overlay = new OverlayHost(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { products, Ui.Cell(OrderPanel(), 0, 1) } });
        Content = _overlay;

        _overlay.Closed += (_, _) => PostRefresh();
        _clockTimer.Tick += (_, _) => RefreshClock();
        Ui.WhileShown(this, Subscribe, Unsubscribe, Refresh);
    }

    public TextBox SearchBox { get; }

    public Button ViewButton { get; }

    public Button FullScreenButton { get; }

    public Button PayButton { get; private set; } = null!;

    public Button ResetButton { get; private set; } = null!;

    public Button ShiftButton { get; private set; } = null!;

    public InfoBar Message { get; } = new();

    /// <summary>The list the till sells from; null: there is none.</summary>
    public ListEntry? List => _list;

    /// <summary>The order of the open list.</summary>
    public Cart Cart => _list is null ? new Cart() : CartOf(_list.Key);

    public PaymentDialog? Payment => _overlay.Dialog as PaymentDialog;

    public ShiftDialog? Shift => _overlay.Dialog as ShiftDialog;

    public ReceiptDialog? ReceiptPaper => _overlay.Dialog as ReceiptDialog;

    /// <summary>The sale booked last, while its change stands on the till.</summary>
    public Sale? LastSale => _lastSale;

    public void CloseDialog() => _overlay.Close();

    public string TotalText => _total.Text ?? "";

    /// <summary>The products on the screen in their order (tests).</summary>
    public IReadOnlyList<ProductTile> Tiles => [.. _products.Children.OfType<TileGrid>().SelectMany(grid => grid.Children.OfType<ProductTile>())];

    /// <summary>The category buttons on the screen: the filter, or the tiles of the drill-down (tests).</summary>
    public IReadOnlyList<Button> CategoryButtons => [.. _chips.Children.OfType<Button>().Concat(_products.Children.OfType<TileGrid>().SelectMany(grid => grid.Children.OfType<Button>()))];

    /// <summary>Somebody is selling: an order is begun, a shift is open, a dialog is open. An update waits for it.</summary>
    public bool IsSelling => _overlay.IsOpen || _carts.Values.Any(cart => !cart.IsEmpty) || (_list is { } list && ShiftService.Current(list.Key) is not null);

    // ---- Keys ------------------------------------------------------------------------------------------------------

    /// <summary>The keys of the till, whatever has the focus (the window asks first); <paramref name="isTyping"/>: the focus is in a field.</summary>
    public bool HandleKey(KeyEventArgs e, bool isTyping)
    {
        var withCommand = e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier);
        if (_overlay.Dialog is OverlayDialog dialog)
        {
            if (e.Key == Key.Escape)
            {
                CloseByPerson();
                return true;
            }

            return (!isTyping || e.Key == Key.Enter) && dialog.HandleKey(e);
        }

        switch (e.Key)
        {
            case Key.F2:
            case Key.Enter when withCommand:
                Pay();
                return true;
            case Key.F4 when !e.KeyModifiers.HasFlag(KeyModifiers.Alt):
                ShowShift();
                return true;
            case Key.F3:
            case Key.F when withCommand && e.KeyModifiers == Ui.CommandKey.Modifier:
                SearchBox.Focus();
                SearchBox.SelectAll();
                return true;
            case Key.P when withCommand:
                _ = PrintLastAsync();
                return true;
            case Key.Delete when withCommand:
                _ = ResetAsync();
                return true;
            case Key.Enter when SearchBox.IsFocused:
                AddFirstFound();
                return true;
            case Key.Escape when SearchBox.Text is { Length: > 0 }:
                SearchBox.Text = "";
                return true;
            case Key.Add or Key.OemPlus when !isTyping && !withCommand && _lastTapped is not null:
                Add(_lastTapped);
                return true;
            case Key.Subtract or Key.OemMinus when !isTyping && !withCommand && _lastTapped is not null:
                Remove(_lastTapped);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Text typed while no field has the focus: digits go into the dialog, letters into the search.</summary>
    public bool HandleText(string? text)
    {
        if (_overlay.Dialog is OverlayDialog dialog)
        {
            return dialog.HandleText(text);
        }

        if (_list is null || text is not { Length: > 0 } || !char.IsLetterOrDigit(text[0]))
        {
            return false;
        }

        SearchBox.Text += text;
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text?.Length ?? 0;
        return true;
    }

    private string _searchBeforeScan = "";

    /// <summary>Something types as fast as a scanner: what its first characters change comes back in <see cref="Scan"/>.</summary>
    public void BeginScan()
    {
        _searchBeforeScan = SearchBox.Text ?? "";
        (_overlay.Dialog as OverlayDialog)?.BeginScan();
    }

    /// <summary>A scanner read a code: its product goes into the order. While somebody pays it changes nothing, and completes nothing.</summary>
    public void Scan(string code)
    {
        if (_overlay.Dialog is ReceiptDialog)
        {
            _overlay.Close(); // the next customer
        }
        else if (_overlay.Dialog is OverlayDialog dialog)
        {
            dialog.ForgetScan();
            return;
        }

        SearchBox.Text = _searchBeforeScan;
        if (_list is not { CanSell: true } list)
        {
            return;
        }

        var clean = Barcodes.Clean(code);
        switch (Barcodes.Find(list.List.Products, code))
        {
            case [var product]:
                Add(product);
                break;
            case { Count: > 1 } several:
                Message.Show(F("Mehrere Produkte haben diesen Barcode: {0}. Tippe das richtige an.", "Several products have this barcode: {0}. Tap the right one.", string.Join(", ", several.Select(product => product.Name))), InfoSeverity.Warning);
                break;
            default:
                var unknown = F("Kein Produkt dieser Liste hat den Barcode {0}.", "No product of this list has the barcode {0}.", clean);
                if (list.CanEdit && list.Connection.CanBarcode && Barcodes.IsValid(clean))
                {
                    Message.Show(unknown, InfoSeverity.Warning, T("Produkt anlegen", "Create product"), () => Ui.MainOf(this)?.ShowProductForm(list.Key, null, clean));
                }
                else
                {
                    Message.Show(unknown, InfoSeverity.Warning);
                }

                break;
        }
    }

    /// <summary>"Beleg drucken": the last sale of this computer at the list.</summary>
    public async Task PrintLastAsync()
    {
        if (_list is not { } list)
        {
            return;
        }

        if ((_lastSale ?? SaleService.Last(list.Key)) is not { } sale)
        {
            Message.Show(T("An dieser Kasse wurde noch nichts verkauft.", "Nothing was sold at this till yet."), InfoSeverity.Info);
            return;
        }

        await SalesPage.PrintAsync(Message, list.Key, sale);
    }

    // ---- What the person does --------------------------------------------------------------------------------------

    public void Add(Product product)
    {
        if (_list is null)
        {
            return;
        }

        _lastTapped = product;
        Message.Hide();
        if (!Cart.Add(product))
        {
            Message.Show(F("Mehr als {0} Stück gehen nicht in eine Bestellung.", "An order holds at most {0} of a product.", Limits.MaxQuantity), InfoSeverity.Warning);
        }
    }

    public void Remove(Product product) => Cart.Remove(product);

    /// <summary>The currency of the list that is open.</summary>
    private Currency ListCurrency => Currencies.Of(_list?.List.Currency);

    /// <summary>Opens the payment of the order.</summary>
    public void Pay()
    {
        if (_list is not { CanSell: true } || Cart.IsEmpty || _overlay.IsOpen)
        {
            return;
        }

        Message.Hide();
        var key = _list.Key;
        var dialog = new PaymentDialog(CartOf(key).Checkout(_list));
        dialog.CloseRequested += (_, _) => CloseByPerson();
        dialog.Booked += (_, sale) =>
        {
            CartOf(key).Sold();
            if (_overlay.Dialog == dialog)
            {
                _overlay.Close();
            }

            if (_list?.Key == key)
            {
                _lastSale = sale;
                SearchBox.Text = "";
                ShowOrder();
            }

            var settings = SettingsService.Get();
            if (settings.PrintEveryReceipt)
            {
                _ = PageActions.RunAsync(Message, () => PrintService.PrintAsync(key, sale));
            }
            else if (_list is { } list && list.Key == key && settings.ShowsReceiptOf(list) && !_overlay.IsOpen)
            {
                ShowReceipt(list, sale);
            }
        };
        _overlay.Show(dialog);
    }

    /// <summary>The receipt of a sale over the till.</summary>
    internal void ShowReceipt(ListEntry list, Sale sale)
    {
        var change = sale.TotalCents < 0 ? F("Ausgezahlt: {0}", "Paid out: {0}", Formats.Amount(-sale.TotalCents, list.Currency)) : F("Rückgeld: {0}", "Change: {0}", Formats.Amount(sale.ChangeCents ?? 0, list.Currency));
        var dialog = new ReceiptDialog(list, sale, change);
        dialog.CloseRequested += (_, _) => _overlay.Close();
        dialog.PrintRequested += async (_, _) =>
        {
            _overlay.Close();
            await SalesPage.PrintAsync(Message, list.Key, sale);
        };
        _overlay.Show(dialog);
    }

    /// <summary>Esc, the cross, a click beside the dialog: not while a sale is being signed.</summary>
    private void CloseByPerson()
    {
        if (Payment is not { IsBooking: true })
        {
            _overlay.Close();
        }
    }

    /// <summary>Opens or closes the shift of the person at this list.</summary>
    public void ShowShift()
    {
        if (_list is null || _overlay.IsOpen)
        {
            return;
        }

        var key = _list.Key;
        var dialog = new ShiftDialog(_list, ShiftService.Current(key));
        dialog.CloseRequested += (_, _) => _overlay.Close();
        dialog.Saved += (_, shift) =>
        {
            _overlay.Close();
            var text = shift.IsOpen ? F("Die Schicht ist offen, mit {0} in der Kasse.", "The shift is open, with {0} in the drawer.", Formats.Amount(shift.Shift.OpeningCents, dialog.Cash.Currency))
                : shift.Row.DifferenceCents == 0 ? T("Die Schicht ist geschlossen. Die Kasse stimmt auf den Cent.", "The shift is closed. The drawer is right to the cent.")
                : F("Die Schicht ist geschlossen. Differenz: {0}.", "The shift is closed. Difference: {0}.", Formats.Signed(shift.Row.DifferenceCents ?? 0, dialog.Cash.Currency));
            var severity = shift.IsOpen || shift.Row.DifferenceCents == 0 ? InfoSeverity.Success : InfoSeverity.Warning;
            Refresh();

            // a closed shift is looked at as a whole, as on the web; a counter in full screen stays at its till
            if (!shift.IsOpen && Ui.MainOf(this) is { IsFullScreen: false } window)
            {
                window.ShowShift(key, shift.Shift.Id);
                window.ShowInfo(text, severity);
                return;
            }

            Message.Show(text, severity);
        };
        _overlay.Show(dialog);
    }

    /// <summary>"Zurücksetzen": empties the order, after a question.</summary>
    public async Task ResetAsync()
    {
        if (Cart.IsEmpty)
        {
            return;
        }

        if (SettingsService.Get().ConfirmReset && !await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Bestellung zurücksetzen?", "Reset the order?"),
                F("{0} für {1} werden aus der Bestellung genommen. Verkauft ist noch nichts.", "{0} for {1} are taken out of the order. Nothing is sold yet.", Items(Cart.ItemCount), Formats.Amount(Cart.TotalCents, ListCurrency)),
                T("Zurücksetzen", "Reset"), isDestructive: true))
        {
            return;
        }

        Cart.Clear();
    }

    public void ChooseCategory(Guid? category)
    {
        _category = category;
        ShowCategories();
        ShowProducts();
        _productScroll.Offset = default;
    }

    private void AddFirstFound()
    {
        if (Tiles.FirstOrDefault() is { } tile && SearchBox.Text is { Length: > 0 })
        {
            Add(tile.Product);
            SearchBox.Text = "";
        }
    }

    // ---- What is shown ---------------------------------------------------------------------------------------------

    /// <summary>Everything again from the store (the page comes, the list or its sales changed).</summary>
    public void Refresh()
    {
        var before = _list?.Key;
        // an archived list does not sell any more, but a shift that is open there can still be closed
        _list = ListService.Current is { } current && (current.List.IsActive || ShiftService.Current(current.Key) is not null) ? current : ListService.List(withArchived: false).FirstOrDefault();
        if (_list?.Key != before)
        {
            _category = null;
            _lastTapped = null;
            _lastSale = null;
            SearchBox.Text = "";
            if (_overlay.IsOpen)
            {
                _overlay.Close();
            }
        }

        if (_list is { } list)
        {
            // an order that is being paid keeps the prices the customer was told; afterwards the order follows the list
            if (Payment is null && CartOf(list.Key).Follow(list.List) is { Count: > 0 } notes)
            {
                Message.Show(string.Join(Environment.NewLine, notes), InfoSeverity.Warning);
            }

            FiscalTill.Follow(list, CartOf(list.Key)); // the list got its security device while an order stood there

            if (_category is { } category && category != NoCategory && list.List.Categories.All(existing => existing.Id != category || !existing.IsActive))
            {
                _category = null;
            }
        }

        if (_list is { List.IsActive: false })
        {
            Message.Show(F("„{0}“ ist archiviert: hier wird nicht mehr verkauft. Deine Schicht kannst du noch schließen.", "“{0}” is archived: nothing is sold here any more. You can still close your shift.", _list.Name), InfoSeverity.Warning);
        }

        _fullScreenTitle.Text = _list?.Name ?? "TapSale";
        // other tills sell all the time: the tiles are made again only when the list itself is another one, else a tap could hit a tile that is just being replaced
        var shown = Signature();
        if (shown != _shown)
        {
            _shown = shown;
            var view = SettingsService.Get().TillView;
            ((MatIcon)ViewButton.Content!).Icon = view == TillView.Tiles ? "list" : "grid";
            var viewName = view == TillView.Tiles ? T("Als Liste", "As a list") : T("Als Kacheln", "As tiles");
            ToolTip.SetTip(ViewButton, viewName);
            AutomationProperties.SetName(ViewButton, viewName);
            _bar.IsVisible = _list is { List.Products.Count: > 0 };
            ShowCategories();
            ShowProducts();
            ShowOrder();
        }

        ShowShiftState();
        RefreshClock();
    }

    /// <summary>Everything the products, the categories and the order on the screen are made of, as one text.</summary>
    private string Signature()
    {
        var settings = SettingsService.Get();
        if (_list is not { } entry)
        {
            return $"none {ConnectionService.List().Count}";
        }

        var pictures = string.Concat(entry.List.Products.Select(product => ProductParts.PictureOf(entry.Key, product) is null ? '0' : '1'));
        return $"{entry.Key} {entry.Name} {entry.List.Currency} {entry.List.Role} {entry.List.IsActive} {entry.List.CategoryDisplayMode} {_category} {settings.TillView} {settings.ShowLastChange} {pictures} "
            + System.Text.Json.JsonSerializer.Serialize(new SaleList { Categories = entry.List.Categories, Products = entry.List.Products }, RecordFormat.Options);
    }

    /// <summary>In full screen the till stands alone: its own bar names the list and shows the time.</summary>
    public void ShowFullScreen(bool isFullScreen)
    {
        _fullScreenBar.IsVisible = isFullScreen;
        FullScreenButton.IsVisible = !isFullScreen;
    }

    private void ShowCategories()
    {
        _chips.Children.Clear();
        if (_list is null)
        {
            return;
        }

        var mode = _list.List.CategoryDisplayMode;
        var categories = ListService.CategoriesOf(_list.List).Where(category => Sold(category.Id).Count > 0).ToList();
        if (categories.Count == 0 || mode == CategoryDisplayMode.Sections)
        {
            return;
        }

        if (mode == CategoryDisplayMode.Drilldown)
        {
            if (_category is { } open)
            {
                var back = new Button { Content = new IconLabel { Icon = "back", Text = T("Alle Kategorien", "All categories") }, Height = 42 };
                back.Click += (_, _) => ChooseCategory(null);
                _chips.Children.Add(back);
                var name = Ui.Text(categories.FirstOrDefault(category => category.Id == open)?.Name ?? T("Weitere", "Others"), null, MatTokens.Type.FsLg, FontWeight.SemiBold);
                name.Margin = new Thickness(8, 0, 0, 0);
                _chips.Children.Add(new Border { Height = 42, Child = name });
            }

            return;
        }

        _chips.Children.Add(Chip(null, T("Alle", "All"), null));
        foreach (var category in categories)
        {
            _chips.Children.Add(Chip(category.Id, category.Name, category));
        }

        if (Sold(NoCategory).Count > 0)
        {
            _chips.Children.Add(Chip(NoCategory, T("Weitere", "Others"), null));
        }
    }

    private Button Chip(Guid? id, string text, Category? category)
    {
        var isChosen = _category == id;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (category is not null)
        {
            content.Children.Add(ProductParts.Symbol(category.Icon, 16));
        }

        var label = Ui.Text(text, null, null, FontWeight.SemiBold);
        label.Use(TextBlock.ForegroundProperty, isChosen ? "Mat.AccentText" : "Mat.Text");
        content.Children.Add(label);
        var chip = new Button { Content = content, Height = 42, Padding = new Thickness(16, 0), CornerRadius = new CornerRadius(21) };
        chip.Use(BackgroundProperty, isChosen ? "Mat.AccentSoft" : "Mat.Surface");
        if (isChosen)
        {
            chip.Use(BorderBrushProperty, "Mat.Accent");
        }

        AutomationProperties.SetName(chip, text);
        chip.Click += (_, _) => ChooseCategory(id);
        return chip;
    }

    private void ShowProducts()
    {
        _products.Children.Clear();
        _tiles.Clear();
        if (_list is not { } entry)
        {
            _products.Children.Add(Empty("tag", T("Noch keine Verkaufsliste", "No sale list yet"), T("Eine Verkaufsliste enthält, was an einem Stand oder auf einem Fest verkauft wird.", "A sale list holds what is sold at a stand or an event."),
                ConnectionService.List().Count == 0 ? null : T("Neue Verkaufsliste", "New sale list"), () => Ui.MainOf(this)?.ShowListForm(null)));
            return;
        }

        var list = entry.List;
        if (ListService.ProductsOf(list).Count == 0)
        {
            _products.Children.Add(Empty("box", T("Noch keine Produkte", "No products yet"), entry.CanEdit
                    ? F("Lege an, was du an „{0}“ verkaufst.", "Add what you sell at “{0}”.", entry.Name)
                    : F("Wer „{0}“ verwaltet, legt die Produkte an. Sie erscheinen dann hier.", "Whoever manages “{0}” adds the products. They appear here then.", entry.Name),
                entry.CanEdit ? T("Produkte anlegen", "Add products") : null, () => Ui.MainOf(this)?.ShowListForm(entry.Key, ListForm.ProductsTab)));
            return;
        }

        var search = (SearchBox.Text ?? "").Trim();
        if (search.Length > 0)
        {
            var found = ListService.ProductsOf(list).Where(product => product.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                .OrderByDescending(product => product.Name.StartsWith(search, StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (found.Count == 0)
            {
                _products.Children.Add(Empty("search", T("Nichts gefunden", "Nothing found"), F("Kein Produkt heißt wie „{0}“.", "No product is named like “{0}”.", search), null, null));
            }
            else
            {
                AddTiles(found);
            }

            return;
        }

        var categories = ListService.CategoriesOf(list).Where(category => Sold(category.Id).Count > 0).ToList();
        if (_category is { } chosen)
        {
            AddTiles(Sold(chosen));
        }
        else if (list.CategoryDisplayMode == CategoryDisplayMode.Filter || categories.Count == 0)
        {
            AddTiles(ListService.ProductsOf(list));
        }
        else if (list.CategoryDisplayMode == CategoryDisplayMode.Sections)
        {
            foreach (var category in categories)
            {
                AddSection(category.Name, category);
            }

            if (Sold(NoCategory).Count > 0)
            {
                AddSection(T("Weitere", "Others"), null);
            }
        }
        else
        {
            AddCategoryTiles(categories);
        }
    }

    private void AddSection(string name, Category? category)
    {
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(2, 0, 0, -6) };
        if (category is not null)
        {
            title.Children.Add(ProductParts.Symbol(category.Icon, 18));
        }

        title.Children.Add(Ui.Text(name, null, MatTokens.Type.FsLg, FontWeight.SemiBold));
        _products.Children.Add(title);
        AddTiles(Sold(category?.Id ?? NoCategory));
    }

    private void AddTiles(IReadOnlyList<Product> products)
    {
        if (_list is not { } entry)
        {
            return;
        }

        var isRow = SettingsService.Get().TillView == TillView.List;
        var grid = new TileGrid { MinTileWidth = isRow ? 100000 : 212, Spacing = isRow ? 8 : 12 };
        foreach (var product in products)
        {
            var tile = new ProductTile(entry, product, isRow, Add, Remove);
            tile.Show(Cart.QuantityOf(product.Id));
            if (!_tiles.TryGetValue(product.Id, out var known))
            {
                _tiles[product.Id] = known = [];
            }

            known.Add(tile);
            grid.Children.Add(tile);
        }

        _products.Children.Add(grid);
    }

    private void AddCategoryTiles(List<Category> categories)
    {
        var grid = new TileGrid { MinTileWidth = 212 };
        void AddTile(Guid id, string name, Control mark, int count)
        {
            mark.Margin = new Thickness(0, 0, 12, 0);
            var tile = new Button
            {
                Height = 108,
                Padding = new Thickness(14, 8),
                CornerRadius = new CornerRadius(MatTokens.Size.RadiusXl),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new DockPanel
                {
                    Children =
                    {
                        Ui.Docked(mark, Dock.Left),
                        new StackPanel
                        {
                            Spacing = 3,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2 },
                                new TextBlock { Text = count == 1 ? T("1 Produkt", "1 product") : F("{0} Produkte", "{0} products", count), FontWeight = FontWeight.Normal }.Themed("MatText.Muted"),
                            },
                        },
                    },
                },
            };
            AutomationProperties.SetName(tile, name);
            tile.Click += (_, _) => ChooseCategory(id);
            grid.Children.Add(tile);
        }

        foreach (var category in categories)
        {
            AddTile(category.Id, category.Name, ProductParts.Mark(category.Color, category.Icon, 56), Sold(category.Id).Count);
        }

        if (Sold(NoCategory).Count > 0)
        {
            AddTile(NoCategory, T("Weitere", "Others"), ProductParts.Mark(Limits.DefaultColor, ProductIcons.Default, 56), Sold(NoCategory).Count);
        }

        _products.Children.Add(grid);
    }

    /// <summary>The products on sale of a category; <see cref="NoCategory"/>: those without one that is shown.</summary>
    private List<Product> Sold(Guid category)
    {
        var list = _list!.List;
        var shown = ListService.CategoriesOf(list).Select(existing => existing.Id).ToHashSet();
        return [.. ListService.ProductsOf(list).Where(product => category == NoCategory ? product.CategoryId is not { } own || !shown.Contains(own) : product.CategoryId == category)];
    }

    // ---- The order -------------------------------------------------------------------------------------------------

    private Control OrderPanel()
    {
        ResetButton = new Button { Content = new IconLabel { Icon = "restore", Text = T("Zurücksetzen", "Reset") } }.Themed("MatButton.Ghost");
        ToolTip.SetTip(ResetButton, $"{T("Bestellung zurücksetzen", "Reset the order")} ({Ui.CommandKey.Name}+{T("Entf", "Del")})");
        ResetButton.Click += async (_, _) => await ResetAsync();
        PayButton = new Button
        {
            Content = _payLabel,
            Height = 66,
            FontSize = MatTokens.Type.FsXl,
            CornerRadius = new CornerRadius(MatTokens.Size.RadiusXl),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        }.Themed("MatButton.Primary");
        ToolTip.SetTip(PayButton, $"{T("Kassieren", "Take payment")} (F2)");
        PayButton.Click += (_, _) => Pay();
        ShiftButton = new Button { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        ShiftButton.Click += (_, _) => ShowShift();
        _count.Themed("MatText.Muted");
        _count.Margin = new Thickness(10, 3, 0, 0);

        var shift = new Border
        {
            Padding = new Thickness(18, 10, 12, 10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new DockPanel { Children = { Ui.Docked(_shiftIcon, Dock.Left), Ui.Docked(ShiftButton, Dock.Right), _shiftText } },
        }.Use(Border.BorderBrushProperty, "Mat.Border");
        var head = new DockPanel
        {
            Margin = new Thickness(18, 14, 10, 10),
            Children = { Ui.Docked(ResetButton, Dock.Right), Ui.Docked(new TextBlock { Text = T("Bestellung", "Order"), FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, Dock.Left), _count },
        };
        var foot = new Border
        {
            Padding = new Thickness(18, 14, 18, 18),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new StackPanel
            {
                Spacing = 12,
                Children = { new DockPanel { Children = { Ui.Docked(Ui.Text(T("Summe", "Total"), "MatText.Muted", MatTokens.Type.FsLg), Dock.Left), _total } }, PayButton },
            },
        }.Use(Border.BorderBrushProperty, "Mat.Border");
        return new Border
        {
            Width = 372,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new DockPanel
            {
                Children =
                {
                    Ui.Docked(shift, Dock.Top), Ui.Docked(head, Dock.Top), Ui.Docked(foot, Dock.Bottom),
                    new Panel { Margin = new Thickness(12, 0, 8, 0), Children = { _orderEmpty, _lineScroll } },
                },
            },
        }.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.Border");
    }

    private void ShowOrder()
    {
        var cart = Cart;
        foreach (var (id, tiles) in _tiles)
        {
            tiles.ForEach(tile => tile.Show(cart.QuantityOf(id)));
        }

        _lines.Children.Clear();
        foreach (var line in cart.Lines)
        {
            _lines.Children.Add(OrderLine(line));
        }

        _count.Text = cart.IsEmpty ? "" : Items(cart.ItemCount);
        _total.Text = Formats.Amount(cart.TotalCents, ListCurrency);
        ResetButton.IsVisible = !cart.IsEmpty;
        PayButton.IsEnabled = !cart.IsEmpty && _list is { CanSell: true };
        _payLabel.Text = cart.TotalCents < 0 ? T("Auszahlen", "Pay out") : T("Kassieren", "Take payment");
        _lineScroll.IsVisible = !cart.IsEmpty;
        _orderEmpty.IsVisible = cart.IsEmpty;
        _orderEmpty.Child = cart.IsEmpty ? OrderEmpty() : null;
    }

    private Control OrderLine(CartLine line)
    {
        Button Step(string icon, string name, Action press)
        {
            var button = new Button { Content = new MatIcon { Icon = icon, Size = 18 }, Width = 44, Height = 44, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);
            button.Click += (_, _) => press();
            return button;
        }

        var quantity = new TextBlock { Text = line.Quantity.ToString(System.Globalization.CultureInfo.CurrentCulture), FontSize = 16, FontWeight = FontWeight.SemiBold, MinWidth = 34, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var steps = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Children =
            {
                Step(line.Quantity == 1 ? "trash" : "minus", F("Ein „{0}“ weniger", "One “{0}” less", line.Product.Name), () => Remove(line.Product)), quantity,
                Step("plus", F("Ein „{0}“ mehr", "One more “{0}”", line.Product.Name), () => Add(line.Product)),
            },
        };
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = line.Product.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = line.Quantity == 1 ? Formats.Amount(line.TotalCents, ListCurrency) : $"{Formats.Amount(line.TotalCents, ListCurrency)}  ({ProductParts.Price(line.Product, ListCurrency)})", TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"),
            },
        };
        return new Border { Padding = new Thickness(10, 8), Child = new DockPanel { Children = { Ui.Docked(steps, Dock.Right), text } } }
            .Use(Border.BackgroundProperty, "Mat.Surface2").Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
    }

    /// <summary>The empty order: what the last customer gets back, until the next product is tapped.</summary>
    private Control OrderEmpty()
    {
        if (_lastSale is { } sale && SettingsService.Get().ShowLastChange)
        {
            var isPayout = sale.TotalCents < 0;
            var amount = new TextBlock { Text = Formats.Amount(isPayout ? -sale.TotalCents : sale.ChangeCents ?? 0, ListCurrency), FontSize = MatTokens.Type.Fs3xl, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
            amount.Use(TextBlock.ForegroundProperty, "Mat.SuccessText");
            return new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new MatIcon { Icon = "check-circle", Size = 34, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) }.Use(MatIcon.ForegroundProperty, "Mat.SuccessText"),
                    new TextBlock { Text = isPayout ? T("Ausgezahlt", "Paid out") : T("Rückgeld", "Change"), HorizontalAlignment = HorizontalAlignment.Center }.Themed("MatText.Muted"),
                    amount,
                    new TextBlock
                    {
                        Text = sale.TenderedCents is { } tendered
                            ? F("{0} verkauft, {1} gegeben", "{0} sold, {1} given", Formats.Amount(sale.TotalCents, ListCurrency), Formats.Amount(tendered, ListCurrency))
                            : F("Beleg {0}", "Receipt {0}", SaleService.NumberOf(sale.Id)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextAlignment = TextAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                    }.Themed("MatText.Muted"),
                    PrintButton(),
                },
            };
        }

        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new MatIcon { Icon = "calculator", Size = 34, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint"),
                new TextBlock { Text = T("Tippe links an, was gekauft wird.", "Tap what is bought at the left."), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"),
            },
        };
    }

    private Button PrintButton()
    {
        var print = new Button { Content = new IconLabel { Icon = "print", Text = T("Beleg drucken", "Print receipt") }, Height = 44, Padding = new Thickness(18, 0), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        ToolTip.SetTip(print, $"{T("Beleg des letzten Verkaufs drucken", "Print the receipt of the last sale")} ({Ui.CommandKey.Name}+P)");
        print.Click += async (_, _) => await PrintLastAsync();
        return print;
    }

    private void ShowShiftState()
    {
        var shift = _list is { } list ? ShiftService.Current(list.Key) : null;
        ShiftButton.IsEnabled = _list is not null;
        ShiftButton.Content = new IconLabel { Icon = shift is null ? "play" : "check", Text = shift is null ? T("Öffnen", "Open") : T("Schließen", "Close") };
        var name = shift is null ? T("Schicht öffnen", "Open a shift") : T("Schicht schließen", "Close the shift");
        ToolTip.SetTip(ShiftButton, $"{name} (F4)");
        AutomationProperties.SetName(ShiftButton, name);
        _shiftText.Text = shift is null
            ? T("Keine Schicht offen", "No shift open")
            : F("Schicht seit {0} · {1}", "Shift since {0} · {1}", Formats.Time(shift.Shift.OpenedAt, _list!.Connection.Zone), Formats.Amount(shift.Row.ExpectedCents, ListCurrency));
        ToolTip.SetTip(_shiftText, shift is null ? T("Mit einer Schicht zählt TapSale mit, was in der Kasse sein sollte.", "With a shift TapSale keeps track of what the drawer should hold.")
            : F("In der Kasse sollten {0} sein.", "The drawer should hold {0}.", Formats.Amount(shift.Row.ExpectedCents, ListCurrency)));
        _shiftText.Use(TextBlock.ForegroundProperty, shift is null ? "Mat.TextMuted" : "Mat.Text");
        _shiftIcon.Use(MatIcon.ForegroundProperty, shift is null ? "Mat.TextFaint" : "Mat.SuccessText");
    }

    private static Control Empty(string icon, string title, string text, string? action, Action? run)
    {
        var panel = new StackPanel
        {
            Spacing = 8,
            MaxWidth = 440,
            Margin = new Thickness(20, 90, 20, 20),
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                Ui.IconTile(icon, 64, 30),
                new TextBlock { Text = title, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 0) }.Themed("MatText.SectionTitle"),
                new TextBlock { Text = text, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"),
            },
        };
        if (action is not null)
        {
            var button = Ui.Button("plus", action, "MatButton.Primary");
            button.HorizontalAlignment = HorizontalAlignment.Center;
            button.Margin = new Thickness(0, 12, 0, 0);
            button.Click += (_, _) => run?.Invoke();
            panel.Children.Add(button);
        }

        return panel;
    }

    private static string Items(int count) => count == 1 ? T("1 Stück", "1 item") : F("{0} Stück", "{0} items", Formats.Count(count));

    private void RefreshClock() => _clock.Text = Formats.Time(AppClock.UtcNow);

    private Cart CartOf(ListKey key)
    {
        if (!_carts.TryGetValue(key, out var cart))
        {
            _carts[key] = cart = new Cart();
            cart.Changed += (_, _) =>
            {
                if (_list is { } open && open.Key == key)
                {
                    FiscalTill.Follow(open, cart);
                }

                if (!cart.IsEmpty)
                {
                    _lastSale = null;
                }

                if (_list?.Key == key)
                {
                    ShowOrder();
                }
            };
        }

        return cart;
    }

    private void Subscribe()
    {
        DataEvents.Changed += OnDataChanged;
        FiscalTill.OutageChanged += OnOutageChanged;
        SettingsService.Changed += OnSettingsChanged;
        _clockTimer.Start();
    }

    private void Unsubscribe()
    {
        DataEvents.Changed -= OnDataChanged;
        FiscalTill.OutageChanged -= OnOutageChanged;
        SettingsService.Changed -= OnSettingsChanged;
        _clockTimer.Stop();
    }

    private void OnDataChanged(object? sender, DataChange change) => PostRefresh();

    private void OnOutageChanged(object? sender, (ListKey List, bool IsOut) outage) => Ui.Post(() =>
    {
        if (_list?.Key != outage.List)
        {
            return;
        }

        if (outage.IsOut)
        {
            Message.Show(T("Die TSE ist nicht erreichbar. Du darfst weiterverkaufen; die Belege sagen es.", "The security device (TSE) cannot be reached. You may go on selling; the receipts say so."), InfoSeverity.Warning);
        }
        else
        {
            Message.Show(T("Die TSE ist wieder erreichbar.", "The security device (TSE) can be reached again."), InfoSeverity.Success);
        }
    });

    private void OnSettingsChanged(object? sender, AppSettings settings) => PostRefresh();

    private void PostRefresh()
    {
        if (_refreshPosted)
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

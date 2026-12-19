using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using MatDesktop;
using TapSale.Controls;
using TapSale.Core.Business;
using TapSale.Core.Models;
using TapSale.Dialogs;

namespace TapSale.Pages;

/// <summary>A product: name, price ("3,50" and "3.50"), kind, category, colour, icon and picture, with the tile as the till will show it.</summary>
internal sealed class ProductForm : UserControl
{
    /// <summary>A picture is made this small before it is kept: a tile needs no more, and a phone's photo would be refused by its size.</summary>
    private const int PictureSize = 640;

    private static readonly ProductKind[] Kinds = [ProductKind.Product, ProductKind.DepositCharge, ProductKind.DepositReturn];

    private readonly PageFrame _frame = new(T("Neues Produkt", "New product"));
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new() { MaxLength = Limits.ProductName };
    private readonly TextBox _price = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ChoiceCards _kind = new(T("Art", "Kind"),
    [
        new CardChoice("0", "tag", T("Produkt", "Product"), T("Etwas, das verkauft wird.", "Something that is sold.")),
        new CardChoice("1", "plus", T("Pfand", "Deposit"), T("Kommt zum Preis dazu, z. B. ein Becher.", "Comes on top of the price, e.g. a cup.")),
        new CardChoice("2", "undo", T("Pfandrückgabe", "Deposit returned"), T("Wird vom Betrag abgezogen oder ausgezahlt.", "Is taken off the amount or paid out.")),
    ]);
    private readonly ComboBox _category = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _tax = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MaxLength = 8 };
    private readonly TextBox _barcode = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MaxLength = Barcodes.MaxLength };
    private readonly MatFormField _taxField;
    private readonly MatFormField _barcodeField;
    private readonly ScanReader _scanner = new();
    private readonly ColorChoice _color = new();
    private readonly IconChoice _icon = new();
    private readonly Button _choosePicture = Ui.Button("image", T("Bild wählen …", "Choose picture …"));
    private readonly Button _removePicture = Ui.Button("x", T("Bild entfernen", "Remove picture"));
    private readonly ToggleSwitch _active = new();
    private readonly ContentControl _preview = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button _save = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");
    private readonly Button _saveAndNew = Ui.Button("plus", T("Speichern und neu", "Save and new"));
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private ListKey _key;
    private Guid? _id;
    private List<Category> _categories = [];
    private byte[]? _newPicture;
    private bool _pictureRemoved;
    private bool _isLoading;
    private Currency _currency = Currencies.Of(null);

    public ProductForm()
    {
        foreach (var (control, name) in new (Control, string)[] { (_name, T("Name", "Name")), (_price, T("Preis", "Price")), (_category, T("Kategorie", "Category")), (_tax, T("Steuersatz in Prozent", "Tax rate in percent")), (_barcode, T("Barcode", "Barcode")) })
        {
            AutomationProperties.SetName(control, name);
        }

        // a scanner ends a code with Enter, which would save the form
        _barcode.AddHandler(TextInputEvent, (_, e) => _scanner.Type(e.Text, ScanClock()), RoutingStrategies.Tunnel);
        _barcode.AddHandler(KeyDownEvent, (_, e) => e.Handled = e.Key == Key.Enter && _scanner.End(ScanClock()) is not null, RoutingStrategies.Tunnel);
        _taxField = _fields.Add(nameof(Product.TaxRate), T("Steuersatz (%)", "Tax rate (%)"), _tax, "");
        _barcodeField = _fields.Add(nameof(Product.Barcode), T("Barcode", "Barcode"), _barcode, "");
        _name.TextChanged += (_, _) => ShowPreview();
        _price.TextChanged += (_, _) => ShowPreview();
        _kind.SelectionChanged += (_, _) => ShowPreview();
        _color.Changed += (_, _) => ShowPreview();
        _icon.Changed += (_, _) => ShowPreview();
        _choosePicture.Click += async (_, _) => await ChoosePictureAsync();
        _removePicture.Click += (_, _) =>
        {
            _newPicture = null;
            _pictureRemoved = true;
            ShowPreview();
        };
        _save.IsDefault = true;
        _save.Click += (_, _) => Save(another: false);
        _saveAndNew.Click += (_, _) => Save(another: true);
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && ListService.Find(_key)?.List.Products.FirstOrDefault(product => product.Id == id) is { } product && await DeleteAsync(this, _frame.Message, _key, product))
            {
                Ui.MainOf(this)?.GoBack();
                Ui.MainOf(this)?.ShowInfo(F("„{0}“ ist gelöscht.", "“{0}” is deleted.", product.Name), InfoSeverity.Success);
            }
        };

        var form = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                FormFields.Pair(_fields.Add(nameof(Product.Name), T("Name", "Name"), _name), _fields.Add(nameof(Product.PriceCents), T("Preis in Euro", "Price in euros"), _price, T("Der Endpreis, z. B. 3,50.", "The final price, e.g. 3.50."))),
                _fields.Add(nameof(Product.Kind), T("Art", "Kind"), _kind),
                FormFields.Pair(_taxField, _barcodeField),
                _fields.Add(nameof(Product.CategoryId), T("Kategorie", "Category"), _category),
                _fields.Add(nameof(Product.Color), T("Farbe", "Color"), _color),
                _fields.Add(nameof(Product.Icon), T("Symbol", "Icon"), _icon),
                _fields.Add(nameof(Product.ImageId), T("Bild", "Picture"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _choosePicture, _removePicture } },
                    T("Ein Bild steht an der Kasse statt des Symbols. Es wird verkleinert.", "The till shows the picture instead of the icon. It is made smaller.")),
                FormFields.SwitchRow(T("Im Verkauf", "On sale"), T("Aus: Das Produkt ist archiviert und steht nicht an der Kasse. Was verkauft wurde, bleibt.", "Off: the product is archived and not shown at the till. What was sold stays."), _active, isLast: true),
            },
        };
        var side = new StackPanel
        {
            Spacing = 10,
            Width = 250,
            Children = { new TextBlock { Text = T("So steht es an der Kasse", "How it looks at the till") }.Themed("MatText.Muted"), _preview },
        };
        _frame.Body = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star) { MaxWidth = 760 }, new ColumnDefinition(36, GridUnitType.Pixel), new ColumnDefinition(GridLength.Auto)], Margin = new Thickness(0, 0, 14, 0), Children = { form, Ui.Cell(side, 0, 2) } },
        };
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete, _saveAndNew));
        Content = _frame;
    }

    internal TextBox NameBox => _name;

    internal TextBox PriceBox => _price;

    internal TextBox TaxBox => _tax;

    internal TextBox BarcodeBox => _barcode;

    /// <summary>The clock of the scanner (tests type at their own speed).</summary>
    internal Func<TimeSpan> ScanClock { get; set; } = () => System.Diagnostics.Stopwatch.GetElapsedTime(0);

    internal ChoiceCards KindCards => _kind;

    internal ComboBox CategoryBox => _category;

    internal ColorChoice Colors => _color;

    internal IconChoice Icons => _icon;

    internal Button SaveButton => _save;

    internal Button SaveAndNewButton => _saveAndNew;

    internal Button ChoosePictureButton => _choosePicture;

    internal Button DeleteButton => _delete;

    internal ToggleSwitch ActiveSwitch => _active;

    internal FormFields Fields => _fields;

    internal InfoBar Message => _frame.Message;

    internal static async Task<bool> DeleteAsync(Control owner, InfoBar message, ListKey key, Product product)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), F("„{0}“ löschen?", "Delete “{0}”?", product.Name), T("Es wurde noch nie verkauft und verschwindet ganz.", "It was never sold and disappears completely."), T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        return await PageActions.RunAsync(message, () =>
        {
            ListService.DeleteProduct(key, product.Id);
            return Task.CompletedTask;
        }, F("„{0}“ ist gelöscht.", "“{0}” is deleted.", product.Name));
    }

    public void Load(ListKey key, Guid? id, Guid? category = null, string? barcode = null)
    {
        _isLoading = true;
        _key = key;
        _id = id;
        _newPicture = null;
        _pictureRemoved = false;
        _fields.Clear();
        _frame.Message.Hide();
        var list = ListService.Get(key);
        _currency = list.Currency;
        var product = id is { } known ? list.List.Products.FirstOrDefault(existing => existing.Id == known) : null;
        _categories = [.. ListService.CategoriesOf(list.List, withArchived: true)];
        _category.ItemsSource = new[] { T("Ohne Kategorie", "No category") }.Concat(_categories.Select(existing => existing.Name)).ToList();
        _category.SelectedIndex = _categories.FindIndex(existing => existing.Id == (product?.CategoryId ?? category)) + 1;
        _frame.TitleText.Text = product?.Name ?? T("Neues Produkt", "New product");
        _frame.Subtitle = F("An „{0}“", "At “{0}”", list.Name);
        _name.Text = product?.Name ?? "";
        _price.Text = product is null ? "" : Money.Plain(product.PriceCents, _currency, MatLanguage.Code);
        // a new product gets the rate of the one made last here, and only then: TapSale never proposes one nobody typed
        var rate = product is null ? ListService.RateForNew(key) : product.TaxRate;
        _tax.Text = rate is { } percent ? TaxRates.Plain(percent, MatLanguage.Code) : "";
        _barcode.Text = product?.Barcode ?? barcode ?? "";
        _tax.IsEnabled = list.Connection.CanTax;
        _barcode.IsEnabled = list.Connection.CanBarcode;
        var update = T("Dafür braucht dieser Server ein Update.", "This server needs an update for this.");
        _taxField.Hint = list.Connection.CanTax ? T("Die Steuer im Preis, sie steht auf dem Beleg. Lass das Feld leer, wenn du keine Umsatzsteuer ausweist, etwa als Kleinunternehmer.", "The tax inside the price; it stands on the receipt. Leave it empty if you charge no VAT, for example as a small business.") : update;
        _barcodeField.Hint = list.Connection.CanBarcode ? T("Scannen oder eintippen. An der Kasse findet ein Scanner damit das Produkt.", "Scan or type it. At the till a scanner then finds the product.") : update;
        _kind.SelectedKey = ((int)(product?.Kind ?? ProductKind.Product)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var look = _categories.FirstOrDefault(existing => existing.Id == category);
        _color.Selected = product?.Color ?? look?.Color ?? Limits.DefaultColor;
        _icon.Selected = product?.Icon ?? look?.Icon ?? ProductIcons.Default;
        _active.IsChecked = product?.IsActive ?? true;
        _saveAndNew.IsVisible = product is null;
        _delete.IsVisible = product is not null && !AccessPolicy.IsDeleteDisabled && !ListService.WasSold(key, product.Id);
        _save.IsEnabled = _saveAndNew.IsEnabled = list.CanEdit;
        _isLoading = false;
        ShowPreview();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _name.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private ProductKind Kind => Kinds[int.Parse(_kind.SelectedKey ?? "0", System.Globalization.CultureInfo.InvariantCulture)];

    private void ShowPreview()
    {
        if (_isLoading)
        {
            return;
        }

        var existing = Existing();
        var picture = _newPicture is { } bytes ? ProductParts.Decode(bytes) : existing is not null && !_pictureRemoved ? ProductParts.PictureOf(_key, existing) : null;
        _removePicture.IsVisible = picture is not null;
        var isPrice = Money.TryParse(_price.Text, _currency, Limits.MaxPriceCents, out var price);
        var name = new TextBlock { Text = string.IsNullOrWhiteSpace(_name.Text) ? T("Name", "Name") : _name.Text.Trim(), FontSize = 15, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxLines = 2 };
        var mark = ProductParts.Mark(_color.Selected, _icon.Selected, 56, picture);
        mark.Margin = new Thickness(0, 0, 12, 0);
        var tile = new Border
        {
            Height = 108,
            Padding = new Thickness(14, 8),
            CornerRadius = new CornerRadius(MatTokens.Size.RadiusXl),
            BorderThickness = new Thickness(1),
            BorderBrush = ProductParts.DataBrush(_color.Selected, 0.45),
            Child = new DockPanel
            {
                Children =
                {
                    Ui.Docked(mark, Dock.Left),
                    new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { name, new TextBlock { Text = isPrice ? Formats.Amount(Kind == ProductKind.DepositReturn ? -price : price, _currency) : "–" }.Themed("MatText.Muted") } },
                },
            },
        }.Use(Border.BackgroundProperty, "Mat.Surface");
        _preview.Content = tile;
    }

    private Product? Existing() => _id is { } id ? ListService.Find(_key)?.List.Products.FirstOrDefault(product => product.Id == id) : null;

    private async Task ChoosePictureAsync()
    {
        var files = await FilePicker.OpenAsync(this, T("Bild wählen", "Choose a picture"), T("Bilder", "Pictures"), [".png", ".jpg", ".jpeg", ".webp", ".gif"], allowMultiple: false);
        if (files.Count == 0)
        {
            return;
        }

        await PageActions.RunAsync(_frame.Message, async () =>
        {
            _newPicture = Smaller(await File.ReadAllBytesAsync(files[0]));
            _pictureRemoved = false;
            ShowPreview();
        }, fields: _fields);
    }

    /// <summary>The picture in at most <see cref="PictureSize"/> px; one that is small already is kept as it is.</summary>
    internal static byte[] Smaller(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var picture = new Bitmap(stream);
            var longest = Math.Max(picture.PixelSize.Width, picture.PixelSize.Height);
            if (longest <= PictureSize && bytes.Length < 1024 * 1024)
            {
                return bytes;
            }

            var scale = Math.Min(1, PictureSize / (double)longest);
            using var small = picture.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)(picture.PixelSize.Width * scale)), Math.Max(1, (int)(picture.PixelSize.Height * scale))));
            using var result = new MemoryStream();
            small.Save(result);
            return result.ToArray();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NullReferenceException)
        {
            throw new BusinessException(T("Dieses Bild kann TapSale nicht lesen (PNG, JPEG, GIF oder WebP).", "TapSale cannot read this picture (PNG, JPEG, GIF or WebP)."), nameof(Product.ImageId));
        }
    }

    private void Save(bool another)
    {
        _fields.Clear();
        _frame.Message.Hide();
        try
        {
            var category = _category.SelectedIndex > 0 ? _categories[_category.SelectedIndex - 1].Id : (Guid?)null;
            var saved = ListService.SaveProduct(_key, _id, new ProductInput(_name.Text ?? "", _price.Text ?? "", Kind, category, _color.Selected, _icon.Selected, _active.IsChecked == true, _tax.Text ?? "", _barcode.Text ?? ""));
            _id = saved.Id; // when the picture is refused, the product is there already: saving again changes it
            if (_newPicture is { } picture)
            {
                ListService.SetImage(_key, saved.Id, picture);
            }
            else if (_pictureRemoved && saved.ImageId is not null)
            {
                ListService.RemoveImage(_key, saved.Id);
            }

            var message = F("„{0}“ ist gespeichert.", "“{0}” is saved.", saved.Name);
            if (another)
            {
                Load(_key, null, category);
                _frame.Message.Show(message, InfoSeverity.Success);
                return;
            }

            Ui.MainOf(this)?.GoBack();
            Ui.MainOf(this)?.ShowInfo(message, InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }
}

/// <summary>A category: name, colour, icon, shown or hidden.</summary>
internal sealed class CategoryForm : UserControl
{
    private readonly PageFrame _frame = new(T("Neue Kategorie", "New category"));
    private readonly FormFields _fields = new();
    private readonly TextBox _name = new() { MaxLength = Limits.CategoryName };
    private readonly ColorChoice _color = new();
    private readonly IconChoice _icon = new();
    private readonly ToggleSwitch _active = new();
    private readonly Button _save = Ui.Button("save", T("Speichern", "Save"), "MatButton.Primary");
    private readonly Button _back = Ui.Button("back", T("Zurück", "Back"));
    private readonly Button _delete = Ui.Button("trash", T("Löschen", "Delete"), "MatButton.Danger");
    private ListKey _key;
    private Guid? _id;

    public CategoryForm()
    {
        AutomationProperties.SetName(_name, T("Name", "Name"));
        _save.IsDefault = true;
        _save.Click += (_, _) => Save();
        _back.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        _delete.Click += async (_, _) =>
        {
            if (_id is { } id && ListService.Find(_key)?.List.Categories.FirstOrDefault(category => category.Id == id) is { } category && await DeleteAsync(this, _frame.Message, _key, category))
            {
                Ui.MainOf(this)?.GoBack();
                Ui.MainOf(this)?.ShowInfo(F("„{0}“ ist gelöscht.", "“{0}” is deleted.", category.Name), InfoSeverity.Success);
            }
        };
        _frame.Body = PageFrame.FormBody(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                _fields.Add(nameof(Category.Name), T("Name", "Name"), _name),
                _fields.Add(nameof(Category.Color), T("Farbe", "Color"), _color),
                _fields.Add(nameof(Category.Icon), T("Symbol", "Icon"), _icon),
                FormFields.SwitchRow(T("An der Kasse zeigen", "Show at the till"), T("Aus: Ihre Produkte stehen unter „Weitere“.", "Off: its products are listed under “Others”."), _active, isLast: true),
            },
        });
        _frame.SetFooter(PageFrame.FormActions(_save, _back, _delete));
        Content = _frame;
    }

    internal TextBox NameBox => _name;

    internal Button SaveButton => _save;

    internal ColorChoice Colors => _color;

    internal IconChoice Icons => _icon;

    internal static async Task<bool> DeleteAsync(Control owner, InfoBar message, ListKey key, Category category)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(owner), F("Kategorie „{0}“ löschen?", "Delete the category “{0}”?", category.Name), T("Ihre Produkte bleiben, ohne Kategorie.", "Its products stay, without a category."), T("Löschen", "Delete"), isDestructive: true))
        {
            return false;
        }

        return await PageActions.RunAsync(message, () =>
        {
            ListService.DeleteCategory(key, category.Id);
            return Task.CompletedTask;
        }, F("„{0}“ ist gelöscht.", "“{0}” is deleted.", category.Name));
    }

    public void Load(ListKey key, Guid? id)
    {
        _key = key;
        _id = id;
        _fields.Clear();
        _frame.Message.Hide();
        var list = ListService.Get(key);
        var category = id is { } known ? list.List.Categories.FirstOrDefault(existing => existing.Id == known) : null;
        _frame.TitleText.Text = category?.Name ?? T("Neue Kategorie", "New category");
        _frame.Subtitle = F("An „{0}“", "At “{0}”", list.Name);
        _name.Text = category?.Name ?? "";
        _color.Selected = category?.Color ?? Limits.DefaultColor;
        _icon.Selected = category?.Icon ?? ProductIcons.Default;
        _active.IsChecked = category?.IsActive ?? true;
        _delete.IsVisible = category is not null && !AccessPolicy.IsDeleteDisabled;
        _save.IsEnabled = list.CanEdit;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _name.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void Save()
    {
        _fields.Clear();
        _frame.Message.Hide();
        try
        {
            var saved = ListService.SaveCategory(_key, _id, new CategoryInput(_name.Text ?? "", _color.Selected, _icon.Selected, _active.IsChecked == true));
            Ui.MainOf(this)?.GoBack();
            Ui.MainOf(this)?.ShowInfo(F("„{0}“ ist gespeichert.", "“{0}” is saved.", saved.Name), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!_fields.ShowError(exception.Field, exception.Message))
            {
                _frame.Message.Show(exception.Message, InfoSeverity.Error);
            }
        }
    }
}

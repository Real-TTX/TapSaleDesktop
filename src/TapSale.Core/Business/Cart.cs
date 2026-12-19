using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>One line of the order: the product in the version it was tapped in, and how many.</summary>
public sealed record CartLine(Product Product, int Quantity)
{
    public long TotalCents => SaleRules.LineTotal(Product.Kind, Product.PriceCents, Quantity);
}

/// <summary>
/// The order at the till: what is tapped before it is paid. It lives in memory, one per list, and follows the list: a product that was archived or deleted
/// meanwhile leaves it, a new price is taken over – and the till says so (<see cref="Follow"/>).
/// </summary>
public sealed class Cart
{
    private readonly List<CartLine> _lines = [];

    /// <summary>Raised after every change of the order.</summary>
    public event EventHandler? Changed;

    /// <summary>At a list with a security device (TSE): the order as it was begun there (<see cref="FiscalTill.Follow"/>).</summary>
    public FiscalOrder? Order { get; internal set; }

    /// <summary>What stood in the order before its last change: an order that is emptied is given up with it.</summary>
    public IReadOnlyList<CartLine> Before { get; private set; } = [];

    /// <summary>The lines in the order the products were tapped first.</summary>
    public IReadOnlyList<CartLine> Lines => _lines;

    public bool IsEmpty => _lines.Count == 0;

    public int ItemCount => _lines.Sum(line => line.Quantity);

    /// <summary>What the order comes to; negative when more deposit comes back than is bought.</summary>
    public long TotalCents => _lines.Sum(line => line.TotalCents);

    public int QuantityOf(Guid productId) => _lines.FirstOrDefault(line => line.Product.Id == productId)?.Quantity ?? 0;

    /// <summary>One more of a product; false when the highest quantity is reached or the order has no room for another line.</summary>
    public bool Add(Product product) => SetQuantity(product, QuantityOf(product.Id) + 1);

    public bool Remove(Product product) => SetQuantity(product, QuantityOf(product.Id) - 1);

    /// <summary>Sets how many (0: the line goes).</summary>
    public bool SetQuantity(Product product, int quantity)
    {
        Before = [.. _lines];
        var index = _lines.FindIndex(line => line.Product.Id == product.Id);
        if (quantity <= 0)
        {
            if (index < 0)
            {
                return false;
            }

            _lines.RemoveAt(index);
        }
        else if (quantity > Limits.MaxQuantity || (index < 0 && _lines.Count >= Limits.SaleLines))
        {
            return false;
        }
        else if (index < 0)
        {
            _lines.Add(new CartLine(product, quantity));
        }
        else
        {
            _lines[index] = _lines[index] with { Quantity = quantity };
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Clear()
    {
        if (_lines.Count > 0)
        {
            Before = [.. _lines];
            _lines.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The order is sold: it goes, and the next product begins another one.</summary>
    public void Sold()
    {
        Order = null;
        Clear();
    }

    /// <summary>Takes the present state of the list into the order; returns a sentence per line that changed (empty: nothing did).</summary>
    public IReadOnlyList<string> Follow(SaleList list)
    {
        var notes = new List<string>();
        var changed = false;
        Before = [.. _lines];
        for (var index = _lines.Count - 1; index >= 0; index--)
        {
            var line = _lines[index];
            var present = list.Products.FirstOrDefault(product => product.Id == line.Product.Id);
            if (present is null || !present.IsActive)
            {
                _lines.RemoveAt(index);
                notes.Insert(0, F("„{0}“ gibt es nicht mehr und wurde aus der Bestellung genommen.", "“{0}” is no longer available and was taken out of the order.", line.Product.Name));
                changed = true;
                continue;
            }

            if (present.VersionId != line.Product.VersionId)
            {
                if (present.PriceCents != line.Product.PriceCents || present.Kind != line.Product.Kind)
                {
                    notes.Insert(0, F("„{0}“ kostet jetzt {1}.", "“{0}” now costs {1}.", present.Name, Money.Format(present.PriceCents, Currencies.Of(list.Currency), CoreLanguage.Code)));
                }

                _lines[index] = line with { Product = present };
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return notes;
    }

    /// <summary>The order as it stands now, ready to be paid: the sale gets its id here, so confirming it twice books it once.</summary>
    public SaleDraft Checkout(ListEntry list) => new(list.Key, list.Currency, Order?.Id ?? Guid.NewGuid(), [.. _lines], TotalCents) { StartedAt = Order?.StartedAt };
}

/// <summary>An order that is being paid. <see cref="SaleId"/> is made when the payment opens: the same draft can only become one sale.</summary>
public sealed record SaleDraft(ListKey List, Currency Currency, Guid SaleId, IReadOnlyList<CartLine> Lines, long TotalCents)
{
    /// <summary>When its first product was tapped, at a list with a security device.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>More deposit comes back than is bought: the till pays out, no cash is taken.</summary>
    public bool IsPayout => TotalCents <= 0;
}

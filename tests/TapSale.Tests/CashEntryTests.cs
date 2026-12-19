using TapSale.Core.Business;

namespace TapSale.Tests;

/// <summary>The keys of the till's keypad.</summary>
public sealed class CashEntryTests
{
    private static CashEntry Typed(string keys, string currency = "EUR")
    {
        var entry = new CashEntry(Currencies.Of(currency));
        entry.Type(keys);
        return entry;
    }

    [Theory]
    [InlineData("20", "20", 2000)]
    [InlineData("12,5", "12,5", 1250)]
    [InlineData("12.50", "12,50", 1250)]
    [InlineData("12,505", "12,50", 1250)] // no third decimal
    [InlineData("1,2,3", "1,23", 123)] // one comma
    [InlineData(",5", "0,5", 50)]
    [InlineData("007", "7", 700)]
    [InlineData("12,", "12,", 1200)]
    [InlineData("123456789", "1234567", 123456700)]
    [InlineData("3x4", "34", 3400)]
    public void Only_keys_that_keep_it_an_amount_count(string keys, string text, long cents)
    {
        var entry = Typed(keys);
        Assert.Equal((text, (long?)cents), (entry.Text, entry.Cents));
    }

    [Theory]
    [InlineData("JPY", "1400", "1400", 1400)]
    [InlineData("JPY", "14,5", "145", 145)] // a yen has no parts: the comma does not count
    [InlineData("IDR", "25000000", "25000000", 25000000)]
    [InlineData("IDR", "1234567890", "123456789", 123456789)]
    [InlineData("KWD", "1,2345", "1,234", 1234)]
    [InlineData("KWD", "5", "5", 5000)]
    [InlineData("CHF", "4,50", "4,50", 450)]
    public void The_keys_keep_the_decimals_of_the_currency(string currency, string keys, string text, long cents)
    {
        var entry = Typed(keys, currency);
        Assert.Equal((text, (long?)cents), (entry.Text, entry.Cents));
    }

    [Fact]
    public void A_note_is_replaced_by_the_next_digit_and_taken_back_by_one_key()
    {
        var entry = new CashEntry(Currencies.Of("EUR"));
        Assert.Null(entry.Cents);
        entry.Set(2000);
        Assert.Equal("20,00", entry.Text);
        entry.Type('5');
        Assert.Equal(500, entry.Cents);
        entry.Set(5000);
        entry.Backspace();
        Assert.True(entry.IsEmpty);
        entry.Type("12");
        entry.Backspace();
        Assert.Equal(100, entry.Cents);
        entry.Clear();
        Assert.Null(entry.Cents);
    }
}

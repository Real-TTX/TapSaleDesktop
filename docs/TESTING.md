# Testing against a real server

`dotnet test TapSale.slnx` needs nothing: the hosts are in memory (`tests/TapSale.Tests/FakeTapSale.cs`). `LiveTests` are skipped then.

With `TAPSALE_LIVE_URL` they run against a real TapSale, **only ever a test server** (address, test accounts and how to set one up: TapSale `docs/TESTING.md`):

```powershell
$env:TAPSALE_LIVE_URL = "http://<test server>:14870"
dotnet test tests/TapSale.Tests --filter LiveTests
```

They need the two accounts of that document and play several computers of both people:

1. The sign-in with a code; the code is confirmed in the web pages over HTTP, as a person would.
2. A list made offline with a category, products, a picture, an order, a shift and sales goes up; 120 more sales in batches; a price changed in between.
3. Sharing: an unknown person, a seller who sees only their own sales, a manager who sees and cancels everything, the long poll, leaving.
4. Two tills of one person, each with a shift of its own: the server refuses the second, its sales are booked without a shift.
5. A list of this computer moves with its shift, its cancellation and two versions of a product; the report is the same before and after.
6. A token that was taken away: signed out, nothing lost, the waiting sale goes after signing in again.

7. A list in won and one in francs, the server's word about the currency.
8. Tax rates, barcodes and the texts of a receipt: set, taken away, read by a fresh computer, moved with every version.
9. With `TAPSALE_LIVE_TSE=1`, when the server speaks to the imitated security device (TapSale `tests/FakeTse`): setting it up, an order begun, sold, given up, sold without an
   answer, cancelled, and the cash of the shift. The list is deleted, its records for the tax office stay: they go with the account.

The lists are called `Live-…` and are deleted at the end, with their sales; a run that broke off leaves one behind.

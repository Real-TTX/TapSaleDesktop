using TapSale.Core.Infrastructure;
using TapSale.Core.Models;

namespace TapSale.Core.Business;

/// <summary>The numbers of a list for chosen days, computed by the domain from the sales known here (the same numbers as at the server, offline too).</summary>
public static class ReportService
{
    public static Report Build(ListKey key, DateOnly? from = null, DateOnly? to = null, string? sellerId = null, Guid? shiftId = null) => TapSaleStore.Read(store =>
    {
        if (store.FindConnection(key.ConnectionId) is not { } connection)
        {
            return new Report();
        }

        // every sale, not only those of the days: a shift is a drawer and counts as a whole
        return Report.Build(store.Sales(key), store.Shifts(key), connection.Zone, new ReportFilter { From = from, To = to, ListId = key.ListId, SellerId = sellerId, ShiftId = shiftId });
    });

    /// <summary>What a sale comes to on average; cancelled ones are taken off at both ends.</summary>
    public static long AverageCents(Report report)
    {
        var sales = report.SaleCount - report.CancellationCount;
        return sales <= 0 ? 0 : (long)Math.Round(report.RevenueCents / (decimal)sales, MidpointRounding.AwayFromZero);
    }

    /// <summary>Today in the time zone of the list's person.</summary>
    public static DateOnly Today(ListKey key) => Days.Of(AppClock.UtcNow, ConnectionService.Find(key.ConnectionId)?.Zone ?? TimeZoneInfo.Local);
}

namespace TapSale.Core.Business;

/// <summary>What changed in the store of this computer.</summary>
public enum DataChange
{
    /// <summary>A connection was made, removed, signed in or out.</summary>
    Connections,

    /// <summary>A list, its categories, products or pictures.</summary>
    Lists,

    /// <summary>A sale, a cancellation or a shift.</summary>
    Sales,

    /// <summary>Something was refused, sent again or removed ("Nicht übertragen").</summary>
    Refused,
}

/// <summary>Tells the windows what is new, whoever changed it: the person here, or the sync. Raised after the change is kept, on any thread.</summary>
public static class DataEvents
{
    public static event EventHandler<DataChange>? Changed;

    internal static void Raise(DataChange change) => Changed?.Invoke(null, change);
}

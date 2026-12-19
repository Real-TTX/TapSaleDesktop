using System.Text.Json;
using Microsoft.Data.Sqlite;
using TapSale.Core.Models;

namespace TapSale.Core.Infrastructure;

/// <summary>
/// The database of this computer (tapsale.db, SQLite): the connections, and for each of them its lists with every product version, sales, shifts and
/// pictures, the one outbox, and what the host refused. Every change is one transaction (<see cref="Write{T}"/>): a sale and its call in the outbox are
/// there together or not at all. The file is written with <c>synchronous=FULL</c>: what <see cref="Write{T}"/> returned from survives a crash and a power cut.
/// Only the business layer uses this class.
/// </summary>
internal static class TapSaleStore
{
    private const int SchemaVersion = 1;

    private static readonly Lock Gate = new();
    private static SqliteConnection? _connection;
    private static string? _openedPath;

    /// <summary>Tests: called at the end of a transaction, before it is committed (an exception here is a crash while writing).</summary>
    internal static Action? BeforeCommitForTests { get; set; }

    /// <summary>One transaction: everything <paramref name="work"/> does is kept together, or nothing of it when it throws.</summary>
    public static T Write<T>(Func<StoreSession, T> work)
    {
        lock (Gate)
        {
            var connection = Open();
            using var transaction = connection.BeginTransaction();
            var result = work(new StoreSession(connection, transaction));
            BeforeCommitForTests?.Invoke();
            transaction.Commit();
            return result;
        }
    }

    public static void Write(Action<StoreSession> work) => Write(session =>
    {
        work(session);
        return true;
    });

    /// <summary>Reads; several reads of one call see the same state.</summary>
    public static T Read<T>(Func<StoreSession, T> work)
    {
        lock (Gate)
        {
            var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: true);
            return work(new StoreSession(connection, transaction));
        }
    }

    /// <summary>Closes the file (the end of the app, the uninstall, the tests); the next call opens it again.</summary>
    public static void Close()
    {
        lock (Gate)
        {
            if (_connection is not null)
            {
                _connection.Dispose();
                SqliteConnection.ClearAllPools();
            }

            _connection = null;
            _openedPath = null;
        }
    }

    private static SqliteConnection Open()
    {
        var path = AppPaths.DatabaseFile;
        if (_connection is not null && _openedPath == path)
        {
            return _connection;
        }

        _connection?.Dispose();
        _connection = null;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
            Migrate(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        _connection = connection;
        _openedPath = path;
        return connection;
    }

    private static void Migrate(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
        {
            throw new InvalidOperationException($"tapsale.db has version {version}; this TapSale knows {SchemaVersion}. Install the newest TapSale.");
        }

        if (version == SchemaVersion)
        {
            return;
        }

        // The records are kept as the JSON of the app API; the columns beside it are what is searched and sorted by.
        Execute(connection, $"""
            BEGIN;
            CREATE TABLE IF NOT EXISTS Connection (
                Id TEXT NOT NULL PRIMARY KEY, Json TEXT NOT NULL, ProtectedToken TEXT NOT NULL DEFAULT '', CreateDate TEXT NOT NULL, UpdateDate TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS SaleList (
                ConnectionId TEXT NOT NULL REFERENCES Connection(Id) ON DELETE CASCADE, Id TEXT NOT NULL, Json TEXT NOT NULL,
                FeedCursor INTEGER NOT NULL DEFAULT 0, FeedRevision INTEGER NOT NULL DEFAULT -1, PRIMARY KEY (ConnectionId, Id)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS ProductVersion (
                ConnectionId TEXT NOT NULL REFERENCES Connection(Id) ON DELETE CASCADE, ListId TEXT NOT NULL, Id TEXT NOT NULL, ProductId TEXT NOT NULL,
                Sequence INTEGER NOT NULL, Json TEXT NOT NULL, PRIMARY KEY (ConnectionId, ListId, Id)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS Sale (
                ConnectionId TEXT NOT NULL REFERENCES Connection(Id) ON DELETE CASCADE, Id TEXT NOT NULL, ListId TEXT NOT NULL, ShiftId TEXT NULL,
                OriginalId TEXT NULL, SoldAt INTEGER NOT NULL, Json TEXT NOT NULL, PRIMARY KEY (ConnectionId, Id)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS IX_Sale_List ON Sale (ConnectionId, ListId, SoldAt);
            CREATE INDEX IF NOT EXISTS IX_Sale_Shift ON Sale (ConnectionId, ShiftId);
            CREATE UNIQUE INDEX IF NOT EXISTS UX_Sale_Original ON Sale (ConnectionId, OriginalId) WHERE OriginalId IS NOT NULL;
            CREATE TABLE IF NOT EXISTS Shift (
                ConnectionId TEXT NOT NULL REFERENCES Connection(Id) ON DELETE CASCADE, Id TEXT NOT NULL, ListId TEXT NOT NULL, SellerId TEXT NOT NULL,
                OpenedAt INTEGER NOT NULL, IsOpen INTEGER NOT NULL, Json TEXT NOT NULL, PRIMARY KEY (ConnectionId, Id)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS IX_Shift_List ON Shift (ConnectionId, ListId, OpenedAt);
            CREATE TABLE IF NOT EXISTS Image (
                ConnectionId TEXT NOT NULL REFERENCES Connection(Id) ON DELETE CASCADE, Id TEXT NOT NULL, Bytes BLOB NOT NULL, PRIMARY KEY (ConnectionId, Id));
            CREATE TABLE IF NOT EXISTS Outbox (
                Sequence INTEGER PRIMARY KEY AUTOINCREMENT, ConnectionId TEXT NOT NULL REFERENCES Connection(Id) ON DELETE CASCADE, Kind INTEGER NOT NULL,
                ListId TEXT NOT NULL, RecordId TEXT NOT NULL, Json TEXT NOT NULL, CreateDate TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_Outbox_Connection ON Outbox (ConnectionId, Sequence);
            CREATE INDEX IF NOT EXISTS IX_Outbox_Record ON Outbox (ConnectionId, RecordId);
            CREATE TABLE IF NOT EXISTS Refused (
                ConnectionId TEXT NOT NULL REFERENCES Connection(Id) ON DELETE CASCADE, Id TEXT NOT NULL, Kind INTEGER NOT NULL, Json TEXT NOT NULL,
                RefuseDate TEXT NOT NULL, PRIMARY KEY (ConnectionId, Id, Kind)) WITHOUT ROWID;
            PRAGMA user_version = {SchemaVersion};
            COMMIT;
            """);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}

/// <summary>How far the feed of a list was read.</summary>
/// <param name="Cursor">What to ask after next (<c>after</c>).</param>
/// <param name="Revision">The revision of the list whose sales and shifts are all here; -1: never read.</param>
internal readonly record struct FeedPosition(long Cursor, long Revision)
{
    public static FeedPosition Start => new(0, -1);
}

/// <summary>The reads and writes of one transaction of <see cref="TapSaleStore"/>.</summary>
internal sealed class StoreSession(SqliteConnection connection, SqliteTransaction transaction)
{
    /// <summary>The app's own records (a connection, a refused entry): reflection, this assembly is never trimmed.</summary>
    private static readonly JsonSerializerOptions OwnJson = new(RecordFormat.Options)
    {
        TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.Combine(RecordJsonContext.Default,
            new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()),
    };

    // ---- Connections -----------------------------------------------------------------------------------------------

    public List<Connection> Connections() => Query("SELECT Json FROM Connection ORDER BY CreateDate, Id", ReadOwn<Connection>);

    public Connection? FindConnection(Guid id) => Query("SELECT Json FROM Connection WHERE Id = $id", ReadOwn<Connection>, ("$id", Text(id))).FirstOrDefault();

    public void SaveConnection(Connection record) => Execute("""
        INSERT INTO Connection (Id, Json, CreateDate, UpdateDate) VALUES ($id, $json, $created, $now)
        ON CONFLICT (Id) DO UPDATE SET Json = $json, UpdateDate = $now
        """, ("$id", Text(record.Id)), ("$json", JsonSerializer.Serialize(record, OwnJson)), ("$created", Moments.Write(record.CreatedAt)), ("$now", Moments.Write(AppClock.UtcNow)));

    public string ProtectedToken(Guid connectionId) =>
        Query("SELECT ProtectedToken FROM Connection WHERE Id = $id", reader => reader.GetString(0), ("$id", Text(connectionId))).FirstOrDefault() ?? "";

    public void SaveProtectedToken(Guid connectionId, string value) =>
        Execute("UPDATE Connection SET ProtectedToken = $value WHERE Id = $id", ("$id", Text(connectionId)), ("$value", value));

    /// <summary>Removes the connection with everything that is here of it (its lists, sales, outbox …).</summary>
    public void RemoveConnection(Guid id) => Execute("DELETE FROM Connection WHERE Id = $id", ("$id", Text(id)));

    // ---- Lists -----------------------------------------------------------------------------------------------------

    public List<SaleList> Lists(Guid connectionId) => Query("SELECT Json FROM SaleList WHERE ConnectionId = $connection", Read<SaleList>, ("$connection", Text(connectionId)));

    public SaleList? FindList(ListKey key) =>
        Query("SELECT Json FROM SaleList WHERE ConnectionId = $connection AND Id = $id", Read<SaleList>, ("$connection", Text(key.ConnectionId)), ("$id", Text(key.ListId))).FirstOrDefault();

    /// <summary>Saves a list and the present version of each of its products (a version that is known already stays as it is).</summary>
    public void SaveList(Guid connectionId, SaleList list)
    {
        Execute("""
            INSERT INTO SaleList (ConnectionId, Id, Json) VALUES ($connection, $id, $json)
            ON CONFLICT (ConnectionId, Id) DO UPDATE SET Json = $json
            """, ("$connection", Text(connectionId)), ("$id", Text(list.Id)), ("$json", Write(list)));
        foreach (var product in list.Products)
        {
            SaveVersion(new ListKey(connectionId, list.Id), product.Version());
        }
    }

    /// <summary>Removes the list with its versions, sales and shifts; its calls in the outbox stay (the caller decides about them).</summary>
    public void RemoveList(ListKey key)
    {
        var connection = ("$connection", (object)Text(key.ConnectionId));
        var list = ("$list", (object)Text(key.ListId));
        Execute("DELETE FROM SaleList WHERE ConnectionId = $connection AND Id = $list", connection, list);
        Execute("DELETE FROM ProductVersion WHERE ConnectionId = $connection AND ListId = $list", connection, list);
        Execute("DELETE FROM Sale WHERE ConnectionId = $connection AND ListId = $list", connection, list);
        Execute("DELETE FROM Shift WHERE ConnectionId = $connection AND ListId = $list", connection, list);
    }

    public FeedPosition Feed(ListKey key) => Query("SELECT FeedCursor, FeedRevision FROM SaleList WHERE ConnectionId = $connection AND Id = $id",
        reader => (FeedPosition?)new FeedPosition(reader.GetInt64(0), reader.GetInt64(1)), ("$connection", Text(key.ConnectionId)), ("$id", Text(key.ListId))).FirstOrDefault() ?? FeedPosition.Start;

    public void SaveFeed(ListKey key, FeedPosition position) =>
        Execute("UPDATE SaleList SET FeedCursor = $cursor, FeedRevision = $revision WHERE ConnectionId = $connection AND Id = $id",
            ("$connection", Text(key.ConnectionId)), ("$id", Text(key.ListId)), ("$cursor", position.Cursor), ("$revision", position.Revision));

    // ---- Product versions ------------------------------------------------------------------------------------------

    public void SaveVersion(ListKey key, ProductVersion version) => Execute("""
        INSERT OR IGNORE INTO ProductVersion (ConnectionId, ListId, Id, ProductId, Sequence, Json)
        VALUES ($connection, $list, $id, $product,
            (SELECT COALESCE(MAX(Sequence), 0) + 1 FROM ProductVersion WHERE ConnectionId = $connection AND ListId = $list), $json)
        """, ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)), ("$id", Text(version.Id)), ("$product", Text(version.ProductId)), ("$json", Write(version)));

    public ProductVersion? FindVersion(ListKey key, Guid versionId) =>
        Query("SELECT Json FROM ProductVersion WHERE ConnectionId = $connection AND ListId = $list AND Id = $id", Read<ProductVersion>,
            ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)), ("$id", Text(versionId))).FirstOrDefault();

    /// <summary>Every version of the list in the order they were made.</summary>
    public List<ProductVersion> Versions(ListKey key) =>
        Query("SELECT Json FROM ProductVersion WHERE ConnectionId = $connection AND ListId = $list ORDER BY Sequence", Read<ProductVersion>,
            ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)));

    // ---- Sales -----------------------------------------------------------------------------------------------------

    public Sale? FindSale(Guid connectionId, Guid id) =>
        Query("SELECT Json FROM Sale WHERE ConnectionId = $connection AND Id = $id", Read<Sale>, ("$connection", Text(connectionId)), ("$id", Text(id))).FirstOrDefault();

    /// <summary>The cancellation of a sale, when there is one.</summary>
    public Sale? FindCancellation(Guid connectionId, Guid originalId) =>
        Query("SELECT Json FROM Sale WHERE ConnectionId = $connection AND OriginalId = $id", Read<Sale>, ("$connection", Text(connectionId)), ("$id", Text(originalId))).FirstOrDefault();

    /// <summary>Every cancellation of a list by the sale it cancels.</summary>
    public Dictionary<Guid, Sale> Cancellations(ListKey key) =>
        Query("SELECT Json FROM Sale WHERE ConnectionId = $connection AND ListId = $list AND OriginalId IS NOT NULL", Read<Sale>, ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)))
            .ToDictionary(sale => sale.OriginalId!.Value);

    /// <summary>The sales of a list, oldest first; <paramref name="from"/> counts, <paramref name="to"/> does not.</summary>
    public List<Sale> Sales(ListKey key, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        Query("SELECT Json FROM Sale WHERE ConnectionId = $connection AND ListId = $list AND SoldAt >= $from AND SoldAt < $to ORDER BY SoldAt, Id", Read<Sale>,
            ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)),
            ("$from", from?.ToUnixTimeMilliseconds() ?? long.MinValue), ("$to", to?.ToUnixTimeMilliseconds() ?? long.MaxValue));

    public List<Sale> SalesOfShift(Guid connectionId, Guid shiftId) =>
        Query("SELECT Json FROM Sale WHERE ConnectionId = $connection AND ShiftId = $shift ORDER BY SoldAt, Id", Read<Sale>, ("$connection", Text(connectionId)), ("$shift", Text(shiftId)));

    public bool HasSales(ListKey key) =>
        Count("SELECT EXISTS (SELECT 1 FROM Sale WHERE ConnectionId = $connection AND ListId = $list)", ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId))) > 0;

    /// <summary>Writes a sale; one that is there already is replaced (the host's says when it was recorded). A sale that cancels the same original goes: there is only one.</summary>
    public void SaveSale(Guid connectionId, Sale sale)
    {
        if (sale.OriginalId is { } original)
        {
            Execute("DELETE FROM Sale WHERE ConnectionId = $connection AND OriginalId = $original AND Id <> $id",
                ("$connection", Text(connectionId)), ("$original", Text(original)), ("$id", Text(sale.Id)));
        }

        Execute("""
            INSERT INTO Sale (ConnectionId, Id, ListId, ShiftId, OriginalId, SoldAt, Json) VALUES ($connection, $id, $list, $shift, $original, $sold, $json)
            ON CONFLICT (ConnectionId, Id) DO UPDATE SET ListId = $list, ShiftId = $shift, OriginalId = $original, SoldAt = $sold, Json = $json
            """, ("$connection", Text(connectionId)), ("$id", Text(sale.Id)), ("$list", Text(sale.ListId)), ("$shift", Text(sale.ShiftId)),
            ("$original", Text(sale.OriginalId)), ("$sold", sale.SoldAt.ToUnixTimeMilliseconds()), ("$json", Write(sale)));
    }

    public void RemoveSale(Guid connectionId, Guid id) => Execute("DELETE FROM Sale WHERE ConnectionId = $connection AND Id = $id", ("$connection", Text(connectionId)), ("$id", Text(id)));

    /// <summary>Removes the sales and shifts of a list the host gave (its feed starts again); what still waits in the outbox stays.</summary>
    public void RemoveReceived(ListKey key)
    {
        var connection = ("$connection", (object)Text(key.ConnectionId));
        var list = ("$list", (object)Text(key.ListId));
        Execute("DELETE FROM Sale WHERE ConnectionId = $connection AND ListId = $list AND Id NOT IN (SELECT RecordId FROM Outbox WHERE ConnectionId = $connection)", connection, list);
        Execute("DELETE FROM Shift WHERE ConnectionId = $connection AND ListId = $list AND Id NOT IN (SELECT RecordId FROM Outbox WHERE ConnectionId = $connection)", connection, list);
    }

    // ---- Shifts ----------------------------------------------------------------------------------------------------

    public Shift? FindShift(Guid connectionId, Guid id) =>
        Query("SELECT Json FROM Shift WHERE ConnectionId = $connection AND Id = $id", Read<Shift>, ("$connection", Text(connectionId)), ("$id", Text(id))).FirstOrDefault();

    /// <summary>The open shift of a person at a list.</summary>
    public Shift? OpenShift(ListKey key, string sellerId) =>
        Query("SELECT Json FROM Shift WHERE ConnectionId = $connection AND ListId = $list AND SellerId = $seller AND IsOpen = 1 ORDER BY OpenedAt DESC", Read<Shift>,
            ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)), ("$seller", sellerId)).FirstOrDefault();

    public List<Shift> Shifts(ListKey key) => Query("SELECT Json FROM Shift WHERE ConnectionId = $connection AND ListId = $list ORDER BY OpenedAt DESC", Read<Shift>,
        ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)));

    public void SaveShift(Guid connectionId, Shift shift) => Execute("""
        INSERT INTO Shift (ConnectionId, Id, ListId, SellerId, OpenedAt, IsOpen, Json) VALUES ($connection, $id, $list, $seller, $opened, $open, $json)
        ON CONFLICT (ConnectionId, Id) DO UPDATE SET ListId = $list, SellerId = $seller, OpenedAt = $opened, IsOpen = $open, Json = $json
        """, ("$connection", Text(connectionId)), ("$id", Text(shift.Id)), ("$list", Text(shift.ListId)), ("$seller", shift.Seller.Id),
        ("$opened", shift.OpenedAt.ToUnixTimeMilliseconds()), ("$open", shift.ClosedAt is null ? 1 : 0), ("$json", Write(shift)));

    public void RemoveShift(Guid connectionId, Guid id) => Execute("DELETE FROM Shift WHERE ConnectionId = $connection AND Id = $id", ("$connection", Text(connectionId)), ("$id", Text(id)));

    // ---- Pictures --------------------------------------------------------------------------------------------------

    public byte[]? Image(Guid connectionId, Guid id) =>
        Query("SELECT Bytes FROM Image WHERE ConnectionId = $connection AND Id = $id", reader => (byte[])reader.GetValue(0), ("$connection", Text(connectionId)), ("$id", Text(id))).FirstOrDefault();

    public bool HasImage(Guid connectionId, Guid id) =>
        Count("SELECT EXISTS (SELECT 1 FROM Image WHERE ConnectionId = $connection AND Id = $id)", ("$connection", Text(connectionId)), ("$id", Text(id))) > 0;

    public void SaveImage(Guid connectionId, Guid id, byte[] bytes) =>
        Execute("INSERT OR REPLACE INTO Image (ConnectionId, Id, Bytes) VALUES ($connection, $id, $bytes)", ("$connection", Text(connectionId)), ("$id", Text(id)), ("$bytes", bytes));

    public void RemoveImage(Guid connectionId, Guid id) => Execute("DELETE FROM Image WHERE ConnectionId = $connection AND Id = $id", ("$connection", Text(connectionId)), ("$id", Text(id)));

    /// <summary>The picture got its id from the host.</summary>
    public void RenameImage(Guid connectionId, Guid from, Guid to) =>
        Execute("UPDATE OR REPLACE Image SET Id = $to WHERE ConnectionId = $connection AND Id = $from", ("$connection", Text(connectionId)), ("$from", Text(from)), ("$to", Text(to)));

    public List<Guid> ImageIds(Guid connectionId) => Query("SELECT Id FROM Image WHERE ConnectionId = $connection", reader => Guid.Parse(reader.GetString(0)), ("$connection", Text(connectionId)));

    // ---- Outbox ----------------------------------------------------------------------------------------------------

    public void Enqueue(Guid connectionId, OutboxKind kind, Guid listId, Guid recordId, string json) => Execute("""
        INSERT INTO Outbox (ConnectionId, Kind, ListId, RecordId, Json, CreateDate) VALUES ($connection, $kind, $list, $record, $json, $now)
        """, ("$connection", Text(connectionId)), ("$kind", (int)kind), ("$list", Text(listId)), ("$record", Text(recordId)), ("$json", json), ("$now", Moments.Write(AppClock.UtcNow)));

    /// <summary>The next calls of a connection in their order.</summary>
    public List<OutboxEntry> Outbox(Guid connectionId, int limit = int.MaxValue) =>
        Query("SELECT Sequence, ConnectionId, Kind, ListId, RecordId, Json, CreateDate FROM Outbox WHERE ConnectionId = $connection ORDER BY Sequence LIMIT $limit", ReadOutbox,
            ("$connection", Text(connectionId)), ("$limit", limit));

    /// <summary>Another body for a call that waits; its place in the order stays.</summary>
    public void ReplaceOutbox(long sequence, string json) => Execute("UPDATE Outbox SET Json = $json WHERE Sequence = $sequence", ("$sequence", sequence), ("$json", json));

    public void RemoveOutbox(long sequence) => Execute("DELETE FROM Outbox WHERE Sequence = $sequence", ("$sequence", sequence));

    public List<OutboxEntry> OutboxOf(ListKey key) =>
        Query("SELECT Sequence, ConnectionId, Kind, ListId, RecordId, Json, CreateDate FROM Outbox WHERE ConnectionId = $connection AND ListId = $list ORDER BY Sequence", ReadOutbox,
            ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)));

    public int PendingCount(Guid connectionId) => (int)Count("SELECT COUNT(*) FROM Outbox WHERE ConnectionId = $connection", ("$connection", Text(connectionId)));

    public int PendingSales(Guid connectionId) =>
        (int)Count("SELECT COUNT(*) FROM Outbox WHERE ConnectionId = $connection AND Kind = $kind", ("$connection", Text(connectionId)), ("$kind", (int)OutboxKind.Sale));

    /// <summary>Whether something of the list itself still waits: then what is here is newer than what the host answers.</summary>
    public bool HasPendingCatalogue(ListKey key) =>
        Count("SELECT EXISTS (SELECT 1 FROM Outbox WHERE ConnectionId = $connection AND ListId = $list AND Kind <= $last)",
            ("$connection", Text(key.ConnectionId)), ("$list", Text(key.ListId)), ("$last", (int)OutboxKind.ImageDelete)) > 0;

    public bool IsPending(Guid connectionId, Guid recordId) =>
        Count("SELECT EXISTS (SELECT 1 FROM Outbox WHERE ConnectionId = $connection AND RecordId = $record)", ("$connection", Text(connectionId)), ("$record", Text(recordId))) > 0;

    /// <summary>The records (sales, shifts) of a connection that wait to be sent.</summary>
    public HashSet<Guid> PendingRecords(Guid connectionId) =>
        [.. Query("SELECT DISTINCT RecordId FROM Outbox WHERE ConnectionId = $connection", reader => Guid.Parse(reader.GetString(0)), ("$connection", Text(connectionId)))];

    // ---- Refused ---------------------------------------------------------------------------------------------------

    public void SaveRefused(RefusedEntry entry) => Execute("""
        INSERT OR REPLACE INTO Refused (ConnectionId, Id, Kind, Json, RefuseDate) VALUES ($connection, $id, $kind, $json, $date)
        """, ("$connection", Text(entry.ConnectionId)), ("$id", Text(entry.Id)), ("$kind", (int)entry.Kind), ("$json", JsonSerializer.Serialize(entry, OwnJson)), ("$date", Moments.Write(entry.RefusedAt)));

    public List<RefusedEntry> Refused() => Query("SELECT Json FROM Refused ORDER BY RefuseDate DESC, Id", ReadOwn<RefusedEntry>);

    public int RefusedCount() => (int)Count("SELECT COUNT(*) FROM Refused");

    public void RemoveRefused(Guid connectionId, Guid id, OutboxKind kind) =>
        Execute("DELETE FROM Refused WHERE ConnectionId = $connection AND Id = $id AND Kind = $kind", ("$connection", Text(connectionId)), ("$id", Text(id)), ("$kind", (int)kind));

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    private static string Text(Guid id) => id.ToString("D");

    private static object Text(Guid? id) => id is { } value ? value.ToString("D") : DBNull.Value;

    private static string Write<T>(T record) => JsonSerializer.Serialize(record, RecordFormat.Options);

    private static T Read<T>(SqliteDataReader reader) => JsonSerializer.Deserialize<T>(reader.GetString(0), RecordFormat.Options)
        ?? throw new InvalidDataException($"An empty {typeof(T).Name} in tapsale.db");

    private static T ReadOwn<T>(SqliteDataReader reader) => JsonSerializer.Deserialize<T>(reader.GetString(0), OwnJson)
        ?? throw new InvalidDataException($"An empty {typeof(T).Name} in tapsale.db");

    private static OutboxEntry ReadOutbox(SqliteDataReader reader) => new(reader.GetInt64(0), Guid.Parse(reader.GetString(1)), (OutboxKind)reader.GetInt32(2),
        Guid.Parse(reader.GetString(3)), Guid.Parse(reader.GetString(4)), reader.GetString(5),
        DateTimeOffset.Parse(reader.GetString(6), System.Globalization.CultureInfo.InvariantCulture));

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private long Count(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        command.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql, (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}

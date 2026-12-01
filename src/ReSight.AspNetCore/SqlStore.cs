using System.Data;
using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace ReSight.AspNetCore;

internal sealed class SqlStore : IDisposable
{
    private readonly string connectionString;
    private readonly string scope;
    internal string Scope => scope;
    private readonly NpgsqlDataSource? postgres;
    internal bool IsPostgres => postgres is not null;
    internal string CountRows => IsPostgres ? "COUNT(*)" : "COUNT_BIG(*)";
    internal string CountFailures => IsPostgres ? "COUNT(*) FILTER (WHERE Failed)" : "SUM(CONVERT(bigint,Failed))";
    internal string TimeParameter(string name) => IsPostgres ? name : $"CONVERT(datetime2(3),{name})";
    internal string InsightsSql { get; }
    private readonly string batchSql;
    internal string Script(string name) => Data.Resource((IsPostgres ? "Sql.PostgreSql." : "Sql.") + name + ".sql");
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Ready => ready.Task;

    internal SqlStore(StorageConnection storage, ReSightOptions options, string environment)
    {
        connectionString = storage.ConnectionString;
        switch (storage.Provider)
        {
            case ReSightDatabaseProvider.PostgreSql:
                var builder = new NpgsqlDataSourceBuilder(connectionString);
                builder.ConnectionStringBuilder.ApplicationName = "ReSight.Storage";
                builder.ConnectionStringBuilder.Enlist = false;
                builder.ConfigureTracing(t => t.ConfigureCommandFilter(_ => false));
                postgres = builder.Build();
                break;
            case ReSightDatabaseProvider.SqlServer:
                connectionString = new SqlConnectionStringBuilder(connectionString) { ApplicationName = "ReSight.Storage", Enlist = false }.ConnectionString;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(storage.Provider));
        }
        batchSql = Script("Batch");
        InsightsSql = Script("MapInsights");
        scope = Data.Hash(options.ApplicationName + "\n" + environment);
    }

    internal async Task Initialize(CancellationToken ct)
    {
        await Execute(Script("Schema"), ct);
        ready.TrySetResult();
    }

    public void Dispose() => postgres?.Dispose();

    private DbConnection Connection() => postgres is null ? new SqlConnection(connectionString) : postgres.CreateConnection();

    private DbCommand Command(DbConnection cn, string sql, (string, object?)[] args)
    {
        var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        if (cmd is NpgsqlCommand pg)
        {
            pg.Parameters.AddWithValue("scope", scope);
            foreach (var (name, value) in args)
                pg.Parameters.AddWithValue(name[1..], value is DateTimeOffset time ? time.UtcDateTime : value ?? DBNull.Value);
            return pg;
        }
        var parameters = ((SqlCommand)cmd).Parameters;
        parameters.Add("@scope", SqlDbType.VarChar, 64).Value = scope;
        foreach (var (name, value) in args)
        {
            if (value is string s)
                parameters.Add(name, SqlDbType.NVarChar, s.Length > 4000 ? -1 : Math.Max(1, s.Length)).Value = s;
            else parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return cmd;
    }

    internal async Task<int> Execute(string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cn = Connection();
        await cn.OpenAsync(ct);
        using var cmd = Command(cn, sql, args);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    internal async Task<List<Dictionary<string, object?>>> Read(string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cn = Connection();
        await cn.OpenAsync(ct);
        using var cmd = Command(cn, sql, args);
        using var reader = await cmd.ExecuteReaderAsync(ct);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(i => JsonNamingPolicy.CamelCase.ConvertName(reader.GetName(i))).ToArray();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < columns.Length; i++)
                row[columns[i]] = reader.GetValue(i) switch { DBNull => null, DateTime d => DateTime.SpecifyKind(d, DateTimeKind.Utc), var v => v };
            rows.Add(row);
        }
        return rows;
    }

    internal Task Batch(List<Observation> events, CancellationToken ct) =>
        Execute(batchSql, ct, ("@json", JsonSerializer.Serialize(events, Data.Json)));

    internal Task SaveCatalog(string service, string[] routes, CancellationToken ct) => Execute(IsPostgres ? """
        INSERT INTO ds.Metadata(Scope,Kind,ItemKey,Document) VALUES(@scope,'catalog',@key,@json)
        ON CONFLICT (Scope,Kind,ItemKey) DO UPDATE SET Document=EXCLUDED.Document
        """ : """
        SET XACT_ABORT ON; BEGIN TRANSACTION;
        UPDATE ds.Metadata WITH (UPDLOCK,SERIALIZABLE) SET Document=@json
           WHERE Scope=@scope AND Kind='catalog' AND ItemKey=@key;
        IF @@ROWCOUNT=0 INSERT ds.Metadata(Scope,Kind,ItemKey,Document) VALUES(@scope,'catalog',@key,@json);
        COMMIT;
        """, ct, ("@key", Data.Hash(service)), ("@json", JsonSerializer.Serialize(new { service, routes })));

    internal Task Purge(int days, CancellationToken ct) => Execute(IsPostgres ? """
        DELETE FROM ds.Telemetry WHERE Id IN (SELECT Id FROM ds.Telemetry
            WHERE Scope=@scope AND At < now() - make_interval(days => @days) LIMIT 20000);
        DELETE FROM ds.EmailOutbox WHERE Id IN (SELECT Id FROM ds.EmailOutbox
            WHERE Scope=@scope AND State IN ('Sent','Failed') AND Created < now() - make_interval(days => @days) LIMIT 1000);
        """ : """
        DELETE TOP (20000) FROM ds.Telemetry WHERE Scope=@scope AND At<DATEADD(day,-@days,SYSUTCDATETIME());
        DELETE TOP (1000) FROM ds.EmailOutbox WHERE Scope=@scope AND State IN ('Sent','Failed') AND Created<DATEADD(day,-@days,SYSUTCDATETIME());
        """, ct, ("@days", days));

    internal async Task<List<StoredRule>> Rules(CancellationToken ct)
    {
        var rows = await Read("""SELECT ItemKey AS "itemKey",Document,Revision FROM ds.Metadata WHERE Scope=@scope AND Kind='rule' ORDER BY ItemKey""", ct);
        return rows.Select(r => new StoredRule(Guid.Parse((string)r["itemKey"]!), (int)r["revision"]!,
            JsonSerializer.Deserialize<AlertRule>((string)r["document"]!, Data.Json)!)).ToList();
    }

    internal async Task<bool> SaveRule(Guid id, int revision, AlertRule rule, CancellationToken ct)
    {
        var sql = revision == 0 ? """
            INSERT INTO ds.Metadata(Scope,Kind,ItemKey,Document) VALUES(@scope,'rule',@id,@json)
            """ : """
            UPDATE ds.Metadata SET Document=@json,Revision=Revision+1 WHERE Scope=@scope AND Kind='rule' AND ItemKey=@id AND Revision=@revision
            """;
        return await Execute(sql, ct, ("@id", id.ToString()), ("@json", JsonSerializer.Serialize(rule, Data.Json)), ("@revision", revision)) == 1;
    }
}

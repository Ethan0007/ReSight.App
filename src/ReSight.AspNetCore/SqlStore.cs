using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace ReSight.AspNetCore;

internal sealed class SqlStore
{
    private readonly string connectionString;
    private readonly string scope;
    internal string Scope => scope;
    private readonly string batchSql = Data.Resource("Sql.Batch.sql");
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Ready => ready.Task;

    internal SqlStore(string connection, ReSightOptions options, string environment)
    {
        connectionString = new SqlConnectionStringBuilder(connection) { ApplicationName = "ReSight.Storage", Enlist = false }.ConnectionString;
        scope = Data.Hash(options.ApplicationName + "\n" + environment);
    }

    internal async Task Initialize(CancellationToken ct)
    {
        await Execute(Data.Resource("Sql.Schema.sql"), ct);
        ready.TrySetResult();
    }

    private SqlCommand Command(SqlConnection cn, string sql, (string, object?)[] args)
    {
        var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.Add("@scope", SqlDbType.VarChar, 64).Value = scope;
        foreach (var (name, value) in args)
        {
            if (value is string s)
                cmd.Parameters.Add(name, SqlDbType.NVarChar, s.Length > 4000 ? -1 : Math.Max(1, s.Length)).Value = s;
            else cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return cmd;
    }

    internal async Task<int> Execute(string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cn = new SqlConnection(connectionString);
        await cn.OpenAsync(ct);
        using var cmd = Command(cn, sql, args);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    internal async Task<List<Dictionary<string, object?>>> Read(string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cn = new SqlConnection(connectionString);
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

    internal Task SaveCatalog(string service, string[] routes, CancellationToken ct) => Execute("""
        SET XACT_ABORT ON; BEGIN TRANSACTION;
        UPDATE ds.Metadata WITH (UPDLOCK,SERIALIZABLE) SET Document=@json
           WHERE Scope=@scope AND Kind='catalog' AND ItemKey=@key;
        IF @@ROWCOUNT=0 INSERT ds.Metadata(Scope,Kind,ItemKey,Document) VALUES(@scope,'catalog',@key,@json);
        COMMIT;
        """, ct, ("@key", Data.Hash(service)), ("@json", JsonSerializer.Serialize(new { service, routes })));

    internal Task Purge(int days, CancellationToken ct) => Execute("""
        DELETE TOP (20000) FROM ds.Telemetry WHERE Scope=@scope AND At<DATEADD(day,-@days,SYSUTCDATETIME());
        DELETE TOP (1000) FROM ds.EmailOutbox WHERE Scope=@scope AND State IN ('Sent','Failed') AND Created<DATEADD(day,-@days,SYSUTCDATETIME());
        """, ct, ("@days", days));

    internal async Task<List<StoredRule>> Rules(CancellationToken ct)
    {
        var rows = await Read("SELECT ItemKey,Document,Revision FROM ds.Metadata WHERE Scope=@scope AND Kind='rule' ORDER BY ItemKey", ct);
        return rows.Select(r => new StoredRule(Guid.Parse((string)r["itemKey"]!), (int)r["revision"]!,
            JsonSerializer.Deserialize<AlertRule>((string)r["document"]!, Data.Json)!)).ToList();
    }

    internal async Task<bool> SaveRule(Guid id, int revision, AlertRule rule, CancellationToken ct)
    {
        var sql = revision == 0 ? """
            INSERT ds.Metadata(Scope,Kind,ItemKey,Document) VALUES(@scope,'rule',@id,@json)
            """ : """
            UPDATE ds.Metadata SET Document=@json,Revision=Revision+1 WHERE Scope=@scope AND Kind='rule' AND ItemKey=@id AND Revision=@revision
            """;
        return await Execute(sql, ct, ("@id", id.ToString()), ("@json", JsonSerializer.Serialize(rule, Data.Json)), ("@revision", revision)) == 1;
    }
}

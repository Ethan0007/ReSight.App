using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReSight.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReSight.AspNetCore;

internal static class TestReports
{
    private const int MaxBytes = 96 * 1024;
    private static string Scope(ReSightOptions options) =>
        Data.Hash(JsonSerializer.Serialize(new[] {options.ApplicationName, options.ServiceName}));

    internal static void Map(WebApplication app, RouteGroupBuilder group, string path)
    {
        group.MapGet("/api/tests", Overview);
        group.MapGet("/api/tests/history", History);
        group.MapGet("/api/tests/{id:long}", Details);
        app.MapPost(path + "/api/test-reports", Publish).WithMetadata(new DashboardEndpoint()).AllowAnonymous();
    }

    private static async Task<IResult> Publish(HttpRequest request, ReSightOptions options, SqlStore db, CancellationToken ct)
    {
        var token = options.Tests.PublishToken;
        if (string.IsNullOrWhiteSpace(token)) return Results.NotFound();
        if (!request.IsHttps) return Results.BadRequest(new { error = "HTTPS is required." });
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var auth) ||
            !auth.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(auth.Parameter) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(token)),
                SHA256.HashData(Encoding.UTF8.GetBytes(auth.Parameter)))) return Results.Unauthorized();
        if (!db.Ready.IsCompletedSuccessfully) return Results.StatusCode(503);
        if (!request.HasJsonContentType()) return Results.StatusCode(415);
        if (request.ContentLength > MaxBytes) return Results.StatusCode(413);
        var bytes = new byte[MaxBytes + 1];
        int size = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (size > MaxBytes) return Results.StatusCode(413);
        TestReport? report;
        try { report = JsonSerializer.Deserialize<TestReport>(bytes.AsSpan(0, size), Data.Json); }
        catch (JsonException) { return Results.BadRequest(); }
        if (report is null || !report.Valid()) return Results.BadRequest(new { error = "Invalid test report." });

        var key = Data.Hash(JsonSerializer.Serialize(new { report.BuildId, report.Kind, report.Suite, report.Run, report.Attempt }));
        var rows = await db.Read(db.IsPostgres ? """
            INSERT INTO ds.TestRun(Scope,RunKey,BuildId,Kind,Suite,FinishedAt,Attempt,Document)
            VALUES(@testScope,@key,@build,@kind,@suite,@finished,@attempt,@document)
            ON CONFLICT(Scope,RunKey) DO UPDATE SET RunKey=EXCLUDED.RunKey
            RETURNING CASE WHEN Document=@document THEN 1 ELSE 0 END AS matches
            """ : """
            SET XACT_ABORT ON; BEGIN TRANSACTION;
            IF NOT EXISTS(SELECT 1 FROM ds.TestRun WITH (UPDLOCK,HOLDLOCK) WHERE Scope=@testScope AND RunKey=@key)
                INSERT ds.TestRun(Scope,RunKey,BuildId,Kind,Suite,FinishedAt,Attempt,Document)
                VALUES(@testScope,@key,@build,@kind,@suite,@finished,@attempt,@document);
            SELECT CASE WHEN Document COLLATE Latin1_General_100_BIN2=@document THEN 1 ELSE 0 END Matches
                FROM ds.TestRun WHERE Scope=@testScope AND RunKey=@key;
            COMMIT;
            """, ct, ("@testScope", Scope(options)), ("@key", key), ("@build", report.BuildId), ("@kind", report.Kind),
            ("@suite", report.Suite), ("@finished", report.FinishedAt), ("@attempt", report.Attempt),
            ("@document", JsonSerializer.Serialize(report, Data.Json)));
        return (int)rows[0]["matches"]! == 1 ? Results.NoContent() :
            Results.Conflict(new { error = "A different report already exists for this attempt." });
    }

    private static string Columns(SqlStore db) => db.IsPostgres ? """
        Id::text AS id,BuildId AS "buildId",Kind,Suite,FinishedAt AS "finishedAt",Attempt,
        Document::jsonb->>'status' AS status,Document::jsonb->>'environment' AS environment,
        Document::jsonb->>'total' AS total,Document::jsonb->>'failed' AS failed
        """ : """
        CONVERT(varchar(22),Id) Id,BuildId,Kind,Suite,FinishedAt,Attempt,
        JSON_VALUE(Document,'$.status') Status,JSON_VALUE(Document,'$.environment') Environment,
        JSON_VALUE(Document,'$.total') Total,JSON_VALUE(Document,'$.failed') Failed
        """;

    private static async Task<IResult> Overview(SqlStore db, ReSightOptions o, CancellationToken ct)
    {
        var rows = await db.Read($"""
            WITH runs AS (SELECT *,ROW_NUMBER() OVER (PARTITION BY Kind,Suite ORDER BY FinishedAt DESC,Attempt DESC,Id DESC) Rank
                FROM ds.TestRun WHERE Scope=@testScope AND BuildId=@build)
            SELECT {Columns(db)} FROM runs WHERE Rank=1 ORDER BY Kind,Suite
            """, ct, ("@testScope", Scope(o)), ("@build", o.Tests.BuildId ?? ""));
        return Results.Ok(new { buildId = o.Tests.BuildId, suites = o.Tests.Suites, rows });
    }

    private static async Task<IResult> History(long? before, SqlStore db, ReSightOptions o, CancellationToken ct)
    {
        var rows = await db.Read($"""
            SELECT {Columns(db)} FROM ds.TestRun WHERE Scope=@testScope AND Id<@before ORDER BY ds.TestRun.Id DESC
            OFFSET 0 ROWS FETCH NEXT 26 ROWS ONLY
            """, ct, ("@testScope", Scope(o)), ("@before", before ?? long.MaxValue));
        return Results.Ok(new { rows = rows.Take(25), next = rows.Count > 25 ? rows[24]["id"] : null });
    }

    private static async Task<IResult> Details(long id, SqlStore db, ReSightOptions o, CancellationToken ct)
    {
        var rows = await db.Read("SELECT Document FROM ds.TestRun WHERE Scope=@testScope AND Id=@id",
            ct, ("@testScope", Scope(o)), ("@id", id));
        return rows.Count == 0 ? Results.NotFound() : Results.Content((string)rows[0]["document"]!, "application/json");
    }
}

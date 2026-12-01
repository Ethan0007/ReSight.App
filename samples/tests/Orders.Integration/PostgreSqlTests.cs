using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ReSight.AspNetCore;
using Xunit;

namespace Orders.Integration;

public sealed class PostgreSqlFactAttribute : FactAttribute
{
    public PostgreSqlFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RESIGHT_TEST_POSTGRES")))
            Skip = "Set RESIGHT_TEST_POSTGRES to a PostgreSQL test connection with CREATE DATABASE permission.";
    }
}

[Collection("Dashboard environment")]
public sealed class PostgreSqlTests
{
    private const string Api = "/ReSight.html/api/";
    private sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options);
    private sealed class TestSender : IReSightEmailSender
    {
        public Task SendAsync(ReSightEmail email, CancellationToken ct) => Task.CompletedTask;
    }

    [PostgreSqlFact]
    public async Task RealPostgreSqlCollectsTracesAndServesTheDashboardAcrossInstances()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("RESIGHT_TEST_POSTGRES"));
        await using var admin = new NpgsqlConnection(connection.ConnectionString);
        await admin.OpenAsync();
        var name = "resight_test_" + Guid.NewGuid().ToString("N");
        await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            connection.Database = name;
            connection.Pooling = false;
            await ExerciseHosts(connection.ConnectionString, name);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE {name}", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExerciseHosts(string connection, string database)
    {
        using var certificate = DashboardLoginTests.Certificate();
        var secret = Guid.NewGuid().ToString("N");
        await using var first = Host("explicit", connection, certificate, secret);
        await using var second = Host("context", connection, certificate, secret);
        await Task.WhenAll(first.StartAsync(), second.StartAsync());
        using var client = await SignIn(first, certificate, secret);
        using var replica = await SignIn(second, certificate, secret);
        var from = DateTime.UtcNow.AddHours(-1).ToString("O");
        var range = $"from={from}&to={DateTime.UtcNow.AddHours(1):O}";

        var rule = new { name = "Failure", route = "all", statusGroup = "5xx", threshold = 2,
            minutes = 5, cooldown = 10, recipients = "test@example.invalid", enabled = true };
        var saved = await client.PostAsJsonAsync(Api + "rules", new { id = Guid.Empty, revision = 0, rule });
        saved.EnsureSuccessStatusCode();
        Assert.Single((await Get(client, "rules")).EnumerateArray());
        Assert.Equal("1", await client.GetStringAsync("/query"));
        for (int i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.InternalServerError, (await replica.GetAsync("/failed-query")).StatusCode);

        var map = await WaitFor(client, "map?" + range, m => m.EnumerateArray()
            .Any(e => e.GetProperty("kind").GetString() == "PostgreSQL" && e.GetProperty("calls").GetInt64() == 4));
        var databaseNode = Assert.Single(map.EnumerateArray(), e => e.GetProperty("kind").GetString() == "PostgreSQL");
        Assert.Equal(database, databaseNode.GetProperty("peer").GetString());
        Assert.Equal(3, databaseNode.GetProperty("failures").GetInt64());
        var events = await Get(client, "events?" + range + "&kind=Request&order=oldest&pageSize=1&search=/QUERY");
        var request = Assert.Single(events.GetProperty("rows").EnumerateArray());
        var trace = await Get(replica, "trace/" + request.GetProperty("traceId").GetString());
        var sql = Assert.Single(trace.EnumerateArray(), e => e.GetProperty("kind").GetString() == "PostgreSQL");
        Assert.Equal(request.GetProperty("spanId").GetString(), sql.GetProperty("parentId").GetString());
        Assert.False(sql.GetProperty("failed").GetBoolean());
        Assert.DoesNotContain("private-query-marker", trace.GetRawText());
        var failures = await Get(client, "events?" + range + "&kind=PostgreSQL&failed=true&order=newest&pageSize=1");
        var cursor = failures.GetProperty("next");
        var next = await Get(client, "events?" + range + "&kind=PostgreSQL&failed=true&order=newest&pageSize=1"
            + "&before=" + cursor.GetProperty("before").GetString() + "&cursorAt=" + Uri.EscapeDataString(cursor.GetProperty("cursorAt").GetString()!));
        Assert.NotEqual(failures.GetProperty("rows")[0].GetProperty("id").GetInt64(), next.GetProperty("rows")[0].GetProperty("id").GetInt64());
        Assert.Equal(4, (await Get(client, "map-insights?" + range + "&service=Sample")).GetProperty("summary").GetProperty("requests").GetInt32());
        Assert.Contains((await Get(client, "endpoints?" + range)).EnumerateArray(), e => e.GetProperty("operation").GetString() == "GET /query");
        var preview = await client.PostAsJsonAsync(Api + "preview?" + range, rule);
        preview.EnsureSuccessStatusCode();
        Assert.Equal(3, (await preview.Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("matches").GetInt32());
        var sent = await WaitFor(client, "deliveries", rows => rows.EnumerateArray().Any(r => r.GetProperty("state").GetString() == "Sent"));
        Assert.Single(sent.EnumerateArray());
        await VerifyTestReports(client, secret);
        await first.StopAsync();
        await second.StopAsync();

        foreach (var mode in new[] { "automatic", "named" })
        {
            await using var restarted = Host(mode, connection, certificate, secret);
            await restarted.StartAsync();
            using var reader = await SignIn(restarted, certificate, secret);
            Assert.Equal(trace.GetArrayLength(), (await Get(reader, "trace/" + request.GetProperty("traceId").GetString())).GetArrayLength());
            await restarted.StopAsync();
        }
    }

    private static WebApplication Host(string mode, string connection, X509Certificate2 certificate, string secret)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
        builder.Configuration["ReSight:ApplicationName"] = "StorageTest";
        builder.Configuration["ReSight:ServiceName"] = "Sample";
        builder.Configuration["ReSight:Tests:BuildId"] = "test-build";
        builder.Configuration["ReSight:Tests:PublishToken"] = secret;
        if (mode is "context" or "automatic")
            builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connection));
        if (mode == "named")
        {
            builder.Configuration["ConnectionStrings:ReSight"] = connection;
            builder.Configuration["ReSight:Storage:Provider"] = "PostgreSql";
        }
        builder.Services.AddReSight(options =>
        {
            if (mode == "explicit") options.Storage.UseConnectionString(ReSightDatabaseProvider.PostgreSql, connection);
            if (mode == "context") options.Storage.UseDbContext<AppDbContext>();
            options.Alerts.UseEmailSender<TestSender>();
        });
        var app = builder.Build();
        app.UseReSightView(view => view.UseCredentials(credentials =>
        {
            credentials.Username = "operator";
            credentials.Password = secret;
        }));
        app.MapGet("/query", async () =>
        {
            await using var db = new NpgsqlConnection(connection);
            await db.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT 1 /* private-query-marker */", db);
            return await cmd.ExecuteScalarAsync();
        });
        app.MapGet("/failed-query", async () =>
        {
            await using var db = new NpgsqlConnection(connection);
            await db.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT 1/0", db);
            try { await cmd.ExecuteScalarAsync(); }
            catch (PostgresException) { return Results.StatusCode(500); }
            return Results.Ok();
        });
        return app;
    }

    private static async Task<HttpClient> SignIn(WebApplication app, X509Certificate2 certificate, string password)
    {
        var client = DashboardLoginTests.Client(app, certificate);
        var form = DashboardLoginTests.Token(await client.GetStringAsync("/ReSight.html/sign-in"));
        form["username"] = "operator";
        form["password"] = password;
        var response = await client.PostAsync("/ReSight.html/sign-in", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var info = await WaitFor(client, "info", e => e.TryGetProperty("csrf", out _));
        client.DefaultRequestHeaders.Add("RequestVerificationToken", info.GetProperty("csrf").GetString());
        return client;
    }

    private static async Task<JsonElement> Get(HttpClient client, string path) =>
        await client.GetFromJsonAsync<JsonElement>(Api + path);

    private static async Task<JsonElement> WaitFor(HttpClient client, string path, Func<JsonElement, bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (true)
        {
            using var response = await client.GetAsync(Api + path, timeout.Token);
            if (response.StatusCode != HttpStatusCode.ServiceUnavailable)
            {
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadFromJsonAsync<JsonElement>(timeout.Token);
                if (ready(json)) return json;
            }
            await Task.Delay(150, timeout.Token);
        }
    }

    private static async Task VerifyTestReports(HttpClient client, string secret)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var report = new { buildId = "test-build", kind = "Integration", suite = "Storage", run = "1",
            attempt = 1, environment = "Test", finishedAt = DateTimeOffset.UtcNow, durationMs = 1,
            total = 1, passed = 1, failed = 0, skipped = 0, failedMethods = Array.Empty<string>() };
        for (int i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(Api + "test-reports", report)).StatusCode);
        var history = await Get(client, "tests/history");
        var row = Assert.Single(history.GetProperty("rows").EnumerateArray());
        Assert.Equal("test-build", row.GetProperty("buildId").GetString());
        Assert.Single((await Get(client, "tests")).GetProperty("rows").EnumerateArray());
        Assert.Equal("Passed", (await Get(client, "tests/" + row.GetProperty("id").GetString())).GetProperty("status").GetString());
    }
}

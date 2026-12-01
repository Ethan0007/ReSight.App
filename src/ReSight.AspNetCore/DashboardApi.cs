using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ReSight.AspNetCore;

internal sealed class DashboardEndpoint;
public static class ReSightDashboard
{
    /// <summary>The ReSight icon for use on a host application's sign-in page.</summary>
    public static string IconDataUrl { get; } = LoadIcon();

    private static string LoadIcon()
    {
        using var stream = Data.OpenResource("Brand.Icon.png");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return "data:image/png;base64," + Convert.ToBase64String(buffer.ToArray());
    }

    public static WebApplication UseReSightView(this WebApplication app, Action<ReSightViewOptions>? configure = null)
    {
        var view = new ReSightViewOptions();
        configure?.Invoke(view);
        if (!view.Path.StartsWith('/') || view.Path == "/" || view.Path.IndexOfAny(['?', '#', '{', '}']) >= 0)
            throw new ArgumentException("Use a literal dashboard path beginning with a slash.");
        var path = view.Path.TrimEnd('/');
        app.Services.GetRequiredService<RequestCapture>().DashboardPath = path;
        var group = app.MapGroup(path).WithMetadata(new DashboardEndpoint());
        var signOut = view.SignOut;
        if (view.ConfigureCredentials is { } configureCredentials)
        {
            var credentials = new ReSightDashboardCredentials();
            configureCredentials(credentials);
            var login = new DashboardLogin(app, path, credentials);
            login.Protect(group);
            signOut = login.SignOut;
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(view.AuthorizationPolicy);
            group.RequireAuthorization(view.AuthorizationPolicy);
        }
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
            if (!HttpMethods.IsGet(http.Request.Method))
            {
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "Refresh the dashboard and try again." }); }
            }
            if (http.Request.Path.Value?.Contains(path + "/api/", StringComparison.OrdinalIgnoreCase) == true &&
                !http.RequestServices.GetRequiredService<SqlStore>().Ready.IsCompletedSuccessfully)
                return Results.Json(new { error = "Waiting for telemetry storage. Check the database connection and schema permissions." }, statusCode: 503);
            return await next(context);
        });
        var html = Data.Resource("Dashboard.index.html").Replace("{{ICON}}", IconDataUrl);
        if (signOut is not null)
            group.MapPost("/sign-out", signOut);

        group.MapGet("", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var basePath = WebUtility.HtmlEncode(http.Request.PathBase + path);
            var form = "";
            if (signOut is not null)
            {
                var tokens = antiforgery.GetAndStoreTokens(http);
                form = $"""
                    <form class="sidebar-footer" method="post" action="{basePath}/sign-out">
                        <input type="hidden" name="{WebUtility.HtmlEncode(tokens.FormFieldName)}" value="{WebUtility.HtmlEncode(tokens.RequestToken)}">
                        <button type="submit" title="Sign out" aria-label="Sign out">
                            <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M10 4H4v16h6m-1-8h12m-5-5 5 5-5 5"/></svg>
                            <span>Sign out</span>
                        </button>
                    </form>
                    """;
            }
            return Results.Content(html.Replace("{{BASE}}", basePath).Replace("{{SIGN_OUT_FORM}}", form), "text/html; charset=utf-8");
        });
        group.MapGet("/dashboard.css", () => Results.Content(Data.Resource("Dashboard.dashboard.css"), "text/css"));
        group.MapGet("/dashboard.js", () => Results.Content(Data.Resource("Dashboard.dashboard.js"), "application/javascript"));
        group.MapGet("/intelligence.js", () => Results.Content(Data.Resource("Dashboard.intelligence.js"), "application/javascript"));
        group.MapGet("/intelligence.css", () => Results.Content(Data.Resource("Dashboard.intelligence.css"), "text/css"));
        group.MapGet("/api/info", (HttpContext h, IAntiforgery csrf, ReSightOptions o, IHostEnvironment env, CaptureBuffer buffer) =>
            Results.Ok(new
            {
                application = o.ApplicationName,
                service = o.ServiceName,
                environment = env.EnvironmentName,
                mapPreferenceScope = MapPreferenceScope(h.User, o.ApplicationName, env.EnvironmentName),
                smtp = o.Alerts.SenderType?.Name ?? (o.Alerts.Email.Host.Length > 0 ? o.Alerts.Email.Host : "Unconfigured"),
                from = o.Alerts.Email.From,
                dropped = buffer.Dropped,
                csrf = csrf.GetAndStoreTokens(h).RequestToken
            }));
        group.MapGet("/api/map", Map);
        group.MapGet("/api/map-insights", MapInsights);
        TestReports.Map(app, group, path);
        group.MapGet("/api/events", Events);
        group.MapGet("/api/endpoints", Catalog);
        group.MapGet("/api/trace/{id}", Trace);
        group.MapGet("/api/rules", (SqlStore db, CancellationToken ct) => db.Rules(ct));
        group.MapPost("/api/rules", WriteRule);
        group.MapPost("/api/preview", Preview);
        group.MapPost("/api/test-email", Test);
        group.MapGet("/api/email-settings", (EmailSettings settings, CancellationToken ct) => settings.View(ct));
        group.MapPost("/api/email-settings", async (EmailSettingsInput input, EmailSettings settings, CancellationToken ct) =>
        {
            var (code, message) = await settings.Save(input, ct);
            return code == 200 ? Results.Ok() : Results.Json(new { error = message }, statusCode: code);
        });
        group.MapGet("/api/deliveries", (SqlStore db, CancellationToken ct) => db.Read("""
            SELECT Id,Recipient,Subject,State,Attempts,LastError AS "lastError",Created FROM ds.EmailOutbox
            WHERE Scope=@scope ORDER BY Id DESC OFFSET 0 ROWS FETCH NEXT 30 ROWS ONLY
            """, ct));
        return app;
    }

    private static string MapPreferenceScope(ClaimsPrincipal user, string application, string environment)
    {
        var identity = user.Identities.FirstOrDefault(i => i.IsAuthenticated);
        var subject = identity?.FindFirst(ClaimTypes.NameIdentifier) ?? identity?.FindFirst("sub");
        return Data.Hash(JsonSerializer.Serialize(new[] { application, environment, identity?.AuthenticationType,
            subject?.Issuer, subject?.Value ?? identity?.Name }));
    }

    private static bool Range(DateTimeOffset from, DateTimeOffset to) => to > from && (to - from).TotalDays <= 367;
    private static async Task<IResult> Map(DateTimeOffset from, DateTimeOffset to, SqlStore db, CancellationToken ct)
    {
        if (!Range(from, to)) return Results.BadRequest();
        return Results.Ok(await db.Read($"""
            SELECT Kind,Service,Peer,{db.CountRows} Calls,{db.CountFailures} Failures,AVG(DurationMs) AS "durationMs",MAX(At) AS "lastSeen"
            FROM ds.Telemetry WHERE Scope=@scope AND At>=@from AND At<@to AND Kind IN ('Request','SQL','HTTP','PostgreSQL')
            GROUP BY Kind,Service,Peer ORDER BY Kind,Service,Peer
            """, ct, ("@from", from.UtcDateTime), ("@to", to.UtcDateTime)));
    }
    private static async Task<IResult> MapInsights(DateTimeOffset from, DateTimeOffset to, string service, SqlStore db, CancellationToken ct)
    {
        if (!Range(from, to) || string.IsNullOrWhiteSpace(service) || service.Length > 160) return Results.BadRequest();
        var now = DateTimeOffset.UtcNow;
        if (from.UtcDateTime < DateTime.UnixEpoch || to.Year > 9998) return Results.BadRequest();
        from = DateTimeOffset.FromUnixTimeMilliseconds(from.ToUnixTimeMilliseconds());
        var end = DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(now.ToUnixTimeMilliseconds(), from.ToUnixTimeMilliseconds(), to.ToUnixTimeMilliseconds()));
        var widthMs = Math.Max(1L, (long)Math.Ceiling((end - from).TotalMilliseconds / 24));
        var rows = await db.Read(db.InsightsSql, ct, ("@from", from), ("@end", end),
            ("@previous", from - (end - from)), ("@service", service), ("@bucketMs", widthMs));
        var row = rows.Single();
        return Results.Ok(new { service, from, end, bucketMs = widthMs, asOf = now,
            summary = JsonSerializer.Deserialize<JsonElement>((string)row["summary"]!),
            buckets = JsonSerializer.Deserialize<JsonElement>((string?)row["buckets"] ?? "[]"),
            routes = JsonSerializer.Deserialize<JsonElement>((string?)row["routes"] ?? "[]"),
            topFailure = JsonSerializer.Deserialize<JsonElement>((string?)row["topFailure"] ?? "[]") });
    }

    private static async Task<IResult> Events(DateTimeOffset from, DateTimeOffset to, SqlStore db, CancellationToken ct,
        string? kind, string? peer, string? route, string? service, bool? failed, string? search, long? before,
        string? order, DateTimeOffset? cursorAt, int? statusClass, int? pageSize)
    {
        if (!Range(from, to) || statusClass is < 0 or > 5 || pageSize is < 1 or > 100) return Results.BadRequest();
        var limit = pageSize ?? 100;
        if (order is not (null or "newest" or "oldest") ||
            (order is null ? cursorAt.HasValue : before.HasValue != cursorAt.HasValue))
            return Results.BadRequest();

        var direction = order == "oldest" ? "ASC" : "DESC";
        var comparison = order == "oldest" ? ">" : "<";
        var orderBy = order is null ? "Id DESC" : $"At {direction}, Id {direction}";
        var cursor = before is null ? "" : order is null ? "AND Id < @before" :
            $"AND (At {comparison} {db.TimeParameter("@cursorAt")} OR (At = {db.TimeParameter("@cursorAt")} AND Id {comparison} @before))";
        var contains = db.IsPostgres ? "strpos(lower(Operation),lower(@search))" : "CHARINDEX(@search,Operation)";
        var rows = await db.Read($"""
            SELECT Id,Kind,Service,Peer,Operation,TraceId AS "traceId",SpanId AS "spanId",At,DurationMs AS "durationMs",
              Status,Failed,Level,ExceptionType AS "exceptionType"
            FROM ds.Telemetry WHERE Scope=@scope AND At>={db.TimeParameter("@from")} AND At<{db.TimeParameter("@to")} {cursor}
              AND (@kind='' OR Kind=@kind) AND (@peer='' OR Peer=@peer) AND (@route='' OR Operation=@route)
              AND (@service='' OR Service=@service) AND (@failed=@no OR Failed=@failed)
              AND (@statusClass=-1 OR CASE WHEN Status BETWEEN 100 AND 599 THEN Status/100 ELSE 0 END=@statusClass)
              AND (@search='' OR {contains}>0 OR TraceId=@search OR Peer=@search)
            ORDER BY {orderBy} OFFSET 0 ROWS FETCH NEXT (@take) ROWS ONLY
            """, ct, ("@take", limit + 1), ("@from", from.ToUniversalTime()), ("@to", to.ToUniversalTime()), ("@before", before ?? 0), ("@kind", kind ?? ""),
            ("@cursorAt", cursorAt?.ToUniversalTime()), ("@peer", peer ?? ""), ("@route", route ?? ""),
            ("@service", service ?? ""), ("@failed", failed == true), ("@no", false), ("@search", Data.Limit(search, 200)), ("@statusClass", statusClass ?? -1));
        object? next = null;
        if (rows.Count > limit)
        {
            var last = rows[limit - 1];
            next = order is null ? last["id"] : new { before = Convert.ToString(last["id"], System.Globalization.CultureInfo.InvariantCulture), cursorAt = last["at"] };
        }
        AddExceptionDetails(rows);
        return Results.Ok(new { rows = rows.Take(limit), next });
    }

    private static void AddExceptionDetails(List<Dictionary<string, object?>> rows)
    {
        foreach (var row in rows)
            if (row.Remove("exceptionType", out var value) && value is string type)
                row["exception"] = new { type, message = RequestExceptions.Summary(type) };
    }

    private static async Task<IResult> Trace(string id, SqlStore db, CancellationToken ct)
    {
        if (id.Length != 32 || !id.All(Uri.IsHexDigit)) return Results.BadRequest();
        var rows = await db.Read("""
            SELECT Id,Kind,Service,Peer,Operation,TraceId AS "traceId",SpanId AS "spanId",ParentId AS "parentId",At,
                DurationMs AS "durationMs",Status,Failed,Level,Details,ExceptionType AS "exceptionType"
            FROM ds.Telemetry WHERE Scope=@scope AND TraceId=@id ORDER BY At,Id OFFSET 0 ROWS FETCH NEXT 1000 ROWS ONLY
            """, ct, ("@id", id));
        AddExceptionDetails(rows);
        return Results.Ok(rows);
    }
    private static async Task<IResult> Catalog(DateTimeOffset from, DateTimeOffset to, SqlStore db, CancellationToken ct)
    {
        if (!Range(from, to)) return Results.BadRequest();
        var registered = db.IsPostgres ? """
            SELECT m.document::jsonb->>'service' AS service, j.operation FROM ds.metadata m
            CROSS JOIN LATERAL jsonb_array_elements_text(m.document::jsonb->'routes') j(operation)
            WHERE m.scope=@scope AND m.kind='catalog'
            """ : """
            SELECT JSON_VALUE(m.Document,'$.service') Service,j.value Operation FROM ds.Metadata m
            CROSS APPLY OPENJSON(m.Document,'$.routes') j WHERE m.Scope=@scope AND m.Kind='catalog'
            """;
        return Results.Ok(await db.Read($"""
            WITH calls AS (
              SELECT Service,Operation,{db.CountRows} Calls,{db.CountFailures} Failures,AVG(DurationMs) DurationMs FROM ds.Telemetry
              WHERE Scope=@scope AND Kind='Request' AND At>=@from AND At<@to GROUP BY Service,Operation
            ), routes AS (
              {registered}
              UNION SELECT Service,Operation FROM calls
            )
            SELECT r.Service,r.Operation,COALESCE(c.Calls,0) Calls,COALESCE(c.Failures,0) Failures,c.DurationMs AS "durationMs"
            FROM routes r LEFT JOIN calls c ON r.Service=c.Service AND r.Operation=c.Operation ORDER BY r.Operation,r.Service
            """, ct, ("@from", from.UtcDateTime), ("@to", to.UtcDateTime)));
    }

    private static bool ValidCondition(AlertRule r) => r.Route is { Length: > 0 and <= 512 } && r.StatusGroup is "4xx" or "5xx" or "both"
        && r.Threshold is >= 1 and <= 100000 && r.Minutes is >= 1 and <= 43200 && r.Cooldown is >= 0 and <= 43200;
    private static bool Address(string s) => MailAddress.TryCreate(s, out var a) && a.Address == s && s.Length <= 320;
    private static async Task<IResult> WriteRule(StoredRule input, SqlStore db, CancellationToken ct)
    {
        if (input.Rule is not { } r || !ValidCondition(r) || string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 80 ||
           r.Recipients is not { Length: > 0 and <= 1000 } || input.Revision < 0) return Results.BadRequest(new { error = "Check the rule name, condition and recipients." });
        var recipients = r.Recipients.Split(',').Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!recipients.All(Address)) return Results.BadRequest(new { error = "Enter valid comma-separated email addresses." });
        var id = input.Revision == 0 ? Guid.NewGuid() : input.Id;
        return await db.SaveRule(id, input.Revision, r with { Recipients = string.Join(',', recipients) }, ct)
            ? Results.Ok(new { id }) : Results.Conflict(new { error = "The rule changed. Reopen it before saving." });
    }
    private static async Task<IResult> Preview(AlertRule rule, DateTimeOffset from, DateTimeOffset to, SqlStore db, CancellationToken ct)
    {
        if (!ValidCondition(rule) || !Range(from, to)) return Results.BadRequest();
        return Results.Ok(await db.Read($"""
            SELECT Service,Operation,{db.CountRows} Matches FROM ds.Telemetry WHERE Scope=@scope AND Kind='Request'
            AND At>=@from AND At<@to AND Status BETWEEN 400 AND 599 AND (@route='all' OR Operation=@route)
            AND (@status='both' OR LEFT(@status,1)=CAST(Status/100 AS varchar(1))) GROUP BY Service,Operation
            """, ct, ("@from", from.UtcDateTime), ("@to", to.UtcDateTime), ("@route", rule.Route), ("@status", rule.StatusGroup)));
    }
    private static async Task<IResult> Test(TestEmail input, SqlStore db, EmailSettings settings, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.To) || !Address(input.To)) return Results.BadRequest(new { error = "Enter a valid test recipient." });
        if (await settings.TestProblem(ct) is { } problem) return Results.BadRequest(new { error = problem });
        await db.Execute("""
            INSERT INTO ds.EmailOutbox(Scope,EventKey,RuleKey,Recipient,Subject,Body)
            VALUES(@scope,@eventKey,'test',@to,'ReSight test email','Your ReSight email sender is working.')
            """, ct, ("@to", input.To), ("@eventKey", Guid.NewGuid()));
        return Results.Accepted();
    }
}

using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ReSight.AspNetCore;

internal sealed class DashboardLogin
{
    private const string CookieName = "__Secure-ReSight.Dashboard";
    private readonly string path;
    private readonly IDataProtector protector;
    private readonly byte[] usernameHash;
    private readonly byte[] passwordHash;
    private readonly string sessionStamp;
    private readonly bool configured;
    private readonly FixedWindowRateLimiter attempts = new(new FixedWindowRateLimiterOptions
    {
        PermitLimit = 60, Window = TimeSpan.FromMinutes(1), AutoReplenishment = false
    });

    internal DashboardLogin(WebApplication app, string path)
    {
        this.path = path;
        var username = Environment.GetEnvironmentVariable("ReSight__Dashboard__Username");
        var password = Environment.GetEnvironmentVariable("ReSight__Dashboard__Password");
        configured = !string.IsNullOrWhiteSpace(username) && !string.IsNullOrWhiteSpace(password);
        usernameHash = Hash(username ?? "");
        passwordHash = Hash(password ?? "");
        sessionStamp = Convert.ToHexString(SHA256.HashData([.. usernameHash, .. passwordHash]));
        protector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("ReSight.Dashboard.Session.v1", path);
        app.Lifetime.ApplicationStopped.Register(attempts.Dispose);

        var login = app.MapGroup(path + "/sign-in").WithMetadata(new DashboardEndpoint()).AllowAnonymous();
        login.MapGet("", (HttpContext http, IAntiforgery csrf) => Guard(http) ?? Form(http, csrf));
        login.MapPost("", SubmitAsync);
    }

    internal void Protect(RouteGroupBuilder group)
    {
        // This group owns its login, even when the host has a fallback policy.
        group.AllowAnonymous();
        ((IEndpointConventionBuilder)group).Finally(endpoint =>
        {
            var next = endpoint.RequestDelegate!;
            endpoint.RequestDelegate = async http =>
            {
                var rejection = Guard(http);
                if (rejection is null && HasSession(http))
                {
                    var original = http.User;
                    http.User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "dashboard-admin")], "ReSight.Dashboard"));
                    try { await next(http); }
                    finally { http.User = original; }
                    return;
                }
                rejection ??= HttpMethods.IsGet(http.Request.Method) && http.Request.Path.Equals(new PathString(path))
                    ? Results.LocalRedirect(BasePath(http) + "/sign-in")
                    : Results.Unauthorized();
                await rejection.ExecuteAsync(http);
            };
        });
    }

    private IResult? Guard(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; frame-ancestors 'none'; form-action 'self'; base-uri 'none'";
        if (!http.Request.IsHttps) return Results.Text("Open the dashboard using HTTPS.", statusCode: 400);
        return configured ? null : Results.Text("Dashboard sign-in is not configured.", statusCode: 503);
    }

    private async Task<IResult> SubmitAsync(HttpContext http, IAntiforgery csrf)
    {
        if (Guard(http) is { } rejection) return rejection;
        if (!http.Request.HasFormContentType || http.Request.ContentType!.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
            return Results.StatusCode(415);
        const int limit = 16 * 1024;
        if (http.Request.ContentLength > limit) return Results.StatusCode(413);
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit &&
            (bodyLimit.MaxRequestBodySize is null || bodyLimit.MaxRequestBodySize > limit))
            bodyLimit.MaxRequestBodySize = limit;
        if (!await csrf.IsRequestValidAsync(http)) return Results.BadRequest();
        attempts.TryReplenish();
        using var lease = attempts.AttemptAcquire();
        if (!lease.IsAcquired) return Results.StatusCode(429);
        var fields = await http.Request.ReadFormAsync(http.RequestAborted);
        var valid = CryptographicOperations.FixedTimeEquals(usernameHash, Hash(fields["username"].ToString()))
                  & CryptographicOperations.FixedTimeEquals(passwordHash, Hash(fields["password"].ToString()));
        if (!valid) return Form(http, csrf, failed: true);
        var ticket = SessionProtector(http).Protect(sessionStamp, TimeSpan.FromHours(8));
        http.Response.Cookies.Append(CookieName, ticket, CookieOptionsFor(http));
        return Results.LocalRedirect(BasePath(http));
    }

    private bool HasSession(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(CookieName, out var ticket)) return false;
        try { return SessionProtector(http).Unprotect(ticket) == sessionStamp; }
        catch (CryptographicException) { return false; }
    }

    internal Task<IResult> SignOut(HttpContext http)
    {
        http.Response.Cookies.Delete(CookieName, CookieOptionsFor(http));
        return Task.FromResult(Results.LocalRedirect(BasePath(http) + "/sign-in"));
    }

    private string BasePath(HttpContext http) => http.Request.PathBase.ToUriComponent() + new PathString(path).ToUriComponent();
    private ITimeLimitedDataProtector SessionProtector(HttpContext http) =>
        protector.CreateProtector(BasePath(http)).ToTimeLimitedDataProtector();
    private CookieOptions CookieOptionsFor(HttpContext http) =>
        new() { Path = BasePath(http), Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, IsEssential = true };
    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    private IResult Form(HttpContext http, IAntiforgery csrf, bool failed = false)
    {
        var tokens = csrf.GetAndStoreTokens(http);
        var html = Data.Resource("Dashboard.sign-in.html")
            .Replace("{{ICON}}", ReSightDashboard.IconDataUrl)
            .Replace("{{ACTION}}", WebUtility.HtmlEncode(BasePath(http) + "/sign-in"))
            .Replace("{{FIELD}}", WebUtility.HtmlEncode(tokens.FormFieldName))
            .Replace("{{TOKEN}}", WebUtility.HtmlEncode(tokens.RequestToken))
            .Replace("{{ERROR}}", failed ? "<p role=\"alert\">Incorrect username or password.</p>" : "");
        return Results.Content(html, "text/html; charset=utf-8", statusCode: failed ? 401 : 200);
    }
}

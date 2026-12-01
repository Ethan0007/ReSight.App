using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ReSight.AspNetCore;
using Xunit;

namespace Orders.Integration;

[CollectionDefinition("Dashboard environment", DisableParallelization = true)]
public sealed class DashboardEnvironmentCollection;

[Collection("Dashboard environment")]
public sealed class DashboardLoginTests
{
    private const string View = "/portal/monitor";
    private const string Username = "ReSight__Dashboard__Username";
    private const string Password = "ReSight__Dashboard__Password";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DashboardSignInAndSignOutWorkWithoutIdentityOrADatabase(bool useEnvironmentShortcut)
    {
        var password = Guid.NewGuid().ToString("N");
        using var certificate = Certificate();
        await using var app = CreateHost(certificate, "operator", password, useEnvironmentShortcut);
        await app.StartAsync();
        using var client = Client(app, certificate);
        using var page = await client.GetAsync(View);
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal(View + "/sign-in", page.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(View + "/api/map")).StatusCode);

        var signIn = View + "/sign-in";
        var token = Token(await client.GetStringAsync(signIn));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(signIn,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = "operator", ["password"] = password }))).StatusCode);
        token["username"] = "operator";
        token["password"] = "incorrect";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(signIn, new FormUrlEncodedContent(token))).StatusCode);
        token["password"] = password;
        using var accepted = await client.PostAsync(signIn, new FormUrlEncodedContent(token));
        Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
        Assert.Equal(View, accepted.Headers.Location!.OriginalString);
        var cookie = Assert.Single(accepted.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Secure-ReSight.Dashboard="));
        Assert.Contains("httponly", cookie.ToLowerInvariant());
        Assert.Contains("secure", cookie.ToLowerInvariant());
        Assert.Contains("path=" + View, cookie);
        var html = await client.GetStringAsync(View);
        Assert.Contains("Application map", html);
        // This fixture has no SQL worker. A signed-in API request reaches the storage readiness check.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(View + "/api/info")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(View + "/sign-out", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(View + "/sign-out", new FormUrlEncodedContent(Token(html)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(View + "/api/info")).StatusCode);
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("operator", null, true)]
    [InlineData(null, "configured", true)]
    [InlineData("operator", null, false)]
    [InlineData(null, "configured", false)]
    public async Task MissingCredentialsLockOnlyTheDashboard(string? username, string? password, bool useEnvironmentShortcut)
    {
        using var certificate = Certificate();
        await using var app = CreateHost(certificate, username, password, useEnvironmentShortcut);
        await app.StartAsync();
        using var client = Client(app, certificate);
        foreach (var path in new[] { View, View + "/sign-in", View + "/api/info" })
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(path)).StatusCode);
        Assert.Equal("ok", await client.GetStringAsync("/portal/health"));
    }

    private static WebApplication CreateHost(X509Certificate2 certificate, string? username, string? password, bool useEnvironmentShortcut)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
        builder.Services.AddReSight(o => o.Storage.UseConnectionString(ReSightDatabaseProvider.SqlServer, "Server=unused;Database=unused"));
        foreach (var worker in builder.Services.Where(s => s.ServiceType == typeof(IHostedService)
            && s.ImplementationType?.Assembly == typeof(ReSightRegistration).Assembly).ToArray())
            builder.Services.Remove(worker);
        var app = builder.Build();
        app.UsePathBase("/portal");
        app.UseRouting();
        app.MapGet("/health", () => "ok");
        var oldUsername = Environment.GetEnvironmentVariable(Username);
        var oldPassword = Environment.GetEnvironmentVariable(Password);
        try
        {
            // Configure different process credentials to verify the callback owns both values.
            Environment.SetEnvironmentVariable(Username, useEnvironmentShortcut ? username : "environment-user");
            Environment.SetEnvironmentVariable(Password, useEnvironmentShortcut ? password : Guid.NewGuid().ToString("N"));
            app.UseReSightView(view =>
            {
                view.Path = "/monitor";
                if (useEnvironmentShortcut)
                    view.UseEnvironmentCredentials();
                else
                    view.UseCredentials(login => { login.Username = username; login.Password = password; });
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(Username, oldUsername);
            Environment.SetEnvironmentVariable(Password, oldPassword);
        }
        return app;
    }

    internal static HttpClient Client(WebApplication app, X509Certificate2 certificate)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, remote, _, _) => remote?.Thumbprint == certificate.Thumbprint };
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        return new HttpClient(handler) { BaseAddress = new Uri(addresses.Addresses.Single()) };
    }

    internal static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    internal static Dictionary<string, string> Token(string html)
    {
        var input = Regex.Match(html, "<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]+)\"");
        Assert.True(input.Success);
        return new() { [WebUtility.HtmlDecode(input.Groups[1].Value)] = WebUtility.HtmlDecode(input.Groups[2].Value) };
    }
}

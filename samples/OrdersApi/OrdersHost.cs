using System.ComponentModel.DataAnnotations.Schema;
using ReSight.AspNetCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace OrdersApi;

public sealed record Order(
    [property: DatabaseGenerated(DatabaseGeneratedOption.None)] int Id,
    string Status);

public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options)
    : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<Order> Orders => Set<Order>();
}

public static class OrdersHost
{
    private const string AdminRole = "TelemetryAdmin";

    public static WebApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args.Where(arg => arg != "--init-demo").ToArray());
        var connection = builder.Configuration.GetConnectionString("Orders")
            ?? throw new InvalidOperationException("Configure ConnectionStrings:Orders.");
        builder.Services.AddDbContext<OrdersDbContext>(options => options.UseSqlServer(connection));
        builder.Services.AddIdentity<IdentityUser, IdentityRole>()
            .AddEntityFrameworkStores<OrdersDbContext>();
        builder.Services.ConfigureApplicationCookie(cookie =>
        {
            cookie.LoginPath = "/SignIn";
            cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("ReSightAdmin", policy => policy.RequireRole(AdminRole));
        builder.Services.AddRazorPages();
        builder.Services.AddHttpClient("shipping", client => client.Timeout = TimeSpan.FromSeconds(5));
        return builder;
    }

    public static void ConfigurePipeline(WebApplication app)
    {
        // The development shipping stub has no credentials and accepts a loopback HTTP call.
        app.UseWhen(context => !(app.Environment.IsDevelopment() &&
            context.Request.Path == "/demo/shipping" &&
            context.Connection.RemoteIpAddress is {} ip && System.Net.IPAddress.IsLoopback(ip)),
            pipeline => pipeline.UseHttpsRedirection());
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
    }

    public static void MapEndpoints(WebApplication app)
    {
        app.MapRazorPages();
        app.MapGet("/orders/{id:int}", async (int id, OrdersDbContext db) =>
        {
            var order = await db.Orders.FindAsync(id);
            return order is null ? Results.NotFound() : Results.Ok(order);
        }).RequireAuthorization("ReSightAdmin");

        if (app.Environment.IsDevelopment())
        {
            app.MapGet("/demo/exception", IResult () => throw new NullReferenceException())
                .RequireAuthorization("ReSightAdmin");
            app.MapGet("/demo/shipping", () => new { deliveryDays = 2 });
            app.MapGet("/demo/quote", async (IHttpClientFactory clients) =>
            {
                var local = app.Urls.FirstOrDefault(u => u.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase));
                if (local is null) return Results.StatusCode(503);
                using var client = clients.CreateClient("shipping");
                using var quote = await client.GetAsync(new Uri(new Uri(local), "/demo/shipping"));
                return quote.IsSuccessStatusCode ? Results.Ok(new { shipping = "Available" }) : Results.StatusCode(503);
            });
            app.MapPost("/demo/checkout", (ILoggerFactory logs) =>
            {
                logs.CreateLogger("Orders.Checkout").LogWarning(new EventId(5031), "Demo payment service unavailable");
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            });
            app.MapPost("/demo/order-preview", ([FromBody] PreviewInput input) => Results.Ok(input.ToPreview()))
                .WithReSightRequestFields(nameof(PreviewInput.Region));
        }
    }

    public static async Task InitializeDemoAsync(WebApplication app)
    {
        if (!app.Environment.IsDevelopment())
            throw new InvalidOperationException("Use --init-demo in Development with a fresh sample database.");

        string Required(string key) => app.Configuration[key]
            ?? throw new InvalidOperationException($"Supply {key} through configuration before running --init-demo.");

        var username = Required("Demo:AdminUsername");
        var password = Required("Demo:AdminPassword");
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        // This explicit development command bootstraps the sample host. Normal startup never
        // creates or migrates the application's schema. ReSight owns its tables separately.
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        await db.Database.EnsureCreatedAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (!await roles.RoleExistsAsync(AdminRole))
            Check(await roles.CreateAsync(new IdentityRole(AdminRole)));
        var user = await users.FindByNameAsync(username);
        if (user is null)
        {
            user = new IdentityUser(username);
            Check(await users.CreateAsync(user, password));
        }
        else if (!await users.CheckPasswordAsync(user, password))
        {
            throw new InvalidOperationException("The existing sample account has a different password.");
        }
        if (!await users.IsInRoleAsync(user, AdminRole))
            Check(await users.AddToRoleAsync(user, AdminRole));
        if (!await db.Orders.AnyAsync(o => o.Id == 1))
            db.Orders.Add(new Order(1, "Accepted"));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        Console.WriteLine("Sample database ready. Sign in at /SignIn.");
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(error => error.Description)));
    }
}

public sealed record PreviewInput(string Region, string? Password)
{
    public OrderPreview ToPreview() => new(Region);
}

public sealed record OrderPreview(string Region);

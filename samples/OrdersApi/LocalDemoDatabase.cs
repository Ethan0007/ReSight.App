using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace OrdersApi;

internal static class LocalDemoDatabase
{
    internal static bool IsEnabled(WebApplication app)
    {
        if (!OperatingSystem.IsWindows() || !app.Environment.IsDevelopment()) return false;
        var db = new SqlConnectionStringBuilder(app.Configuration.GetConnectionString("Orders"));
        return db.DataSource.Equals(@"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) &&
               db.InitialCatalog.Equals("DotSightOrdersDemo", StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task PrepareAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("""
            INSERT dbo.Orders (Id, Status)
            SELECT 1, 'Accepted' WHERE NOT EXISTS
                (SELECT 1 FROM dbo.Orders WITH (UPDLOCK, HOLDLOCK) WHERE Id = 1);
            """);
    }
}

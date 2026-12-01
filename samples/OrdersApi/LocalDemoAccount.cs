using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace OrdersApi;

internal static class LocalDemoAccount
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
        var config=app.Configuration;
        // Existing apps use their own identities. This bootstrap is limited to the local sample database.
        if (config["Demo:AdminUsername"] is null && config["Demo:AdminPassword"] is null)
        {
            var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DotSight","OrdersApi");
            Directory.CreateDirectory(directory);
            var path=Path.Combine(directory,"orders-admin.txt");
            if (!File.Exists(path))
            {
                var temporary=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
                await File.WriteAllTextAsync(temporary,"Ds!"+Convert.ToHexString(RandomNumberGenerator.GetBytes(18)).ToLowerInvariant());
                try { File.Move(temporary,path); }
                catch(IOException) when(File.Exists(path)) { File.Delete(temporary); }
            }
            config["Demo:AdminUsername"]="orders-admin";
            config["Demo:AdminPassword"]=(await File.ReadAllTextAsync(path)).Trim();
        }
        await OrdersHost.InitializeDemoAsync(app);
        config["Demo:AdminPassword"]=null;
    }
}

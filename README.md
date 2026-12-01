# ReSight

[![ReSight on NuGet](https://img.shields.io/nuget/v/ReSight?style=flat&logo=nuget&label=NuGet)](https://www.nuget.org/packages/ReSight)
[![Total NuGet downloads](https://img.shields.io/nuget/dt/ReSight?style=flat&logo=nuget&label=downloads)](https://www.nuget.org/packages/ReSight#versions-body-tab)
[![GitHub stars](https://img.shields.io/github/stars/Ethan0007/ReSight.App?style=flat&logo=github&label=stars)](https://github.com/Ethan0007/ReSight.App)
[![Targets .NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://www.nuget.org/packages/ReSight/0.2.0#supportedframeworks-body-tab)
[![MIT license](https://img.shields.io/badge/license-MIT-2E7D32)](https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/LICENSE)

ReSight shows what happens when a request reaches your ASP.NET Core app. Open a request to see its response, how long it took, and which databases or services it called.

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/request-trace-still.png">
  <img src="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/request-trace.svg" alt="A browser, mobile app, or another system calls the application. The 40 ms request includes a 26 ms HTTP call and a 5 ms SQL query.">
</picture>

## 1. Install ReSight

[ReSight 0.2.0 on NuGet](https://www.nuget.org/packages/ReSight/0.2.0) adds PostgreSQL storage and query tracing alongside SQL Server. To install it in an existing .NET 10 web app, run this command from the directory containing its `.csproj`.

~~~sh
dotnet package add ReSight --version 0.2.0
~~~

## 2. Connect your database

ReSight 0.2.0 stores telemetry in SQL Server or PostgreSQL. You can reuse your application's database or give ReSight a dedicated database.

In `Program.cs`, add `using ReSight.AspNetCore;` at the top and register ReSight once, before `builder.Build()`. Choose the example that fits your app.

**Use SQL Server.** If your app already has a connection called `DefaultConnection`, read it by name. Replace `DefaultConnection` with your app’s actual key.

~~~csharp
builder.Services.AddReSight(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("DefaultConnection is missing.");
    options.Storage.UseConnectionString(ReSightDatabaseProvider.SqlServer, connectionString);
});
~~~

For SQL Server with Windows authentication, use your server’s hostname and an existing database. Here’s an example for `appsettings.Development.json`. Replace `sql.example.com` and `MyApp` with your values. The app connects as its Windows account.

~~~json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=sql.example.com;Database=MyApp;Integrated Security=True;Encrypt=True;TrustServerCertificate=False"
  }
}
~~~

In production, supply the SQL Server connection string through your host’s secret settings as `ConnectionStrings__DefaultConnection`. The same C# reads it. To give ReSight its own database, use `ReSight` as the key in the C# example and set `ConnectionStrings__ReSight` in the host.

**Use PostgreSQL.** Set `ConnectionStrings__ReSight` in your host’s secret settings to your Npgsql connection string. For example, a local connection has the form `Host=localhost;Port=5432;Database=myapp;Username=resight;Password=<your-password>`. Supply your own credentials through the host. Use an existing database and an account with permission to create and manage the `ds` schema. Select the provider in `Program.cs`.

~~~csharp
builder.Services.AddReSight(options =>
{
    var connection = builder.Configuration.GetConnectionString("ReSight")
        ?? throw new InvalidOperationException("Set ConnectionStrings__ReSight.");
    options.Storage.UseConnectionString(ReSightDatabaseProvider.PostgreSql, connection);
});
~~~

**Use a registered Entity Framework Core context.** If your app uses SQL Server or Npgsql through EF Core, replace `AppDbContext` with your context type. ReSight reads the provider and connection from that context.

~~~csharp
builder.Services.AddReSight(options => options.Storage.UseDbContext<AppDbContext>());
~~~

**Automatic setup** also works with `builder.Services.AddReSight();`. ReSight first checks for a connection string named `ReSight`. For this setting the default provider is SQL Server. Set `ReSight__Storage__Provider=PostgreSql` to select PostgreSQL. If there is no named connection, ReSight uses the app’s single registered SQL Server or Npgsql context.

On startup, ReSight creates or updates its own tables in the `ds` schema. The database must already exist, and the app’s database account needs permission to create that schema, tables and indexes. [Storage options](https://github.com/Ethan0007/ReSight.App/blob/main/docs/configuration.md#register-the-library)

### Optional email alerts with UseSmtp

To send alerts by email, expand the same `AddReSight` call in `Program.cs`. Keep any storage settings you already have inside that call.

~~~csharp
builder.Services.AddReSight(options =>
{
    var smtp = builder.Configuration.GetSection("ReSight:Email");
    options.Alerts.UseSmtp(email =>
    {
        email.Host = smtp["Host"] ?? "";
        email.Port = smtp.GetValue("Port", 587);
        email.From = smtp["From"] ?? "";
        email.UseStartTls = true;
        email.UseCredentials(
            username: Environment.GetEnvironmentVariable("ReSight__Email__Username"),
            password: Environment.GetEnvironmentVariable("ReSight__Email__Password"));
    });
});
~~~

Set `ReSight__Email__Host` to your provider’s SMTP server and `ReSight__Email__From` to an email address your provider allows you to send from. The example uses STARTTLS on port 587. Set `ReSight__Email__Port` if your provider uses another STARTTLS port.

Save your provider’s SMTP username and password in your hosting environment’s secret settings as `ReSight__Email__Username` and `ReSight__Email__Password`. Restart the app, open **Alerts → Email sender**, enter your address in **Test recipient**, and select **Send test email**. [Create an alert rule](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard.md#set-up-email-alerts)

## 3. Enable the dashboard

After `builder.Build()` and before `app.Run()`, add this block to `Program.cs`. Set `login.Username` and `login.Password` in the callback.

~~~csharp
app.UseReSightView(view =>
{
    view.UseCredentials(login =>
    {
        login.Username = Environment.GetEnvironmentVariable("ReSight__Dashboard__Username");
        login.Password = Environment.GetEnvironmentVariable("ReSight__Dashboard__Password");
    });
});
~~~

## 4. Set your dashboard username and password

Set **`ReSight__Dashboard__Username`** and **`ReSight__Dashboard__Password`** in your hosting environment’s secret settings and restart the app. Choose both values yourself. ReSight reads them from the environment and keeps them out of the database.

For a development session, enter the values in PowerShell 7.2 or later and start your web app from that same terminal.

~~~powershell
$env:ReSight__Dashboard__Username = Read-Host 'Dashboard username'
$env:ReSight__Dashboard__Password = Read-Host 'Dashboard password' -MaskInput
dotnet run
~~~

## 5. Open the dashboard and follow a request

Append `/ReSight.html` to your app’s HTTPS address and sign in with the values you set. For example, if your app listens on `https://localhost:7043`, open `https://localhost:7043/ReSight.html`. Use the available port configured by your project and shown at startup.

Call an endpoint in your app. In **Application map**, select a connection to see its requests. For the full trace, open **All requests → Actions** beside the request. ReSight links the incoming request to its recorded SQL and HTTP calls and saves the trace in your configured database.

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/application-map.png">
  <img src="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/application-map.gif" alt="The ReSight application map shows a failed request and its trace.">
</picture>

## More you can do

- [Explore the map, endpoints, failures and logs](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard.md#use-the-dashboard)
- [Choose which request fields to capture](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard.md#choose-what-to-capture)
- [Set up email alerts](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard.md#set-up-email-alerts)
- [Show unit and integration test results](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard.md#publish-existing-ci-test-results)
- [Manage dashboard access](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard-admin.md) · [Try the sample app](https://github.com/Ethan0007/ReSight.App/blob/main/samples/OrdersApi/README.md)

## License

[![MIT license](https://img.shields.io/badge/License-MIT-yellow.svg)](https://github.com/Ethan0007/ReSight.App/blob/main/LICENSE)

Copyright © 2026 [Joever E. Monceda](https://github.com/Ethan0007) (ReSight Creator).

[GitHub repository](https://github.com/Ethan0007/ReSight.App) · [Report an issue](https://github.com/Ethan0007/ReSight.App/issues) · [@\_EthanHunt07 on X](https://x.com/_EthanHunt07)


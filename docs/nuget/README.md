# ReSight

ReSight adds a self-hosted request dashboard to an ASP.NET Core app. Select a request to see its response status, duration, outgoing HTTP calls, and SQL Server or PostgreSQL queries on one timeline.

![Example of a 40 ms request with a 26 ms HTTP call and a 5 ms SQL query](https://raw.githubusercontent.com/Ethan0007/ReSight.App/9bfed0e532831ecc4401101a7e30ab8ba0dc3d6c/docs/images/request-trace-still.png)

## Install in your app

From your .NET 10 web project directory, run:

```sh
dotnet package add ReSight --version 0.2.0
```

## Configure the dashboard

1. Choose an existing SQL Server or PostgreSQL database. ReSight can use your app’s single registered SQL Server or Npgsql `DbContext`. For a separate database, set `ConnectionStrings__ReSight` in your hosting settings. Set `ReSight__Storage__Provider=PostgreSql` for PostgreSQL. The app needs permission to create and manage the `ds` schema.
2. Choose your dashboard username and password. Set `ReSight__Dashboard__Username` and `ReSight__Dashboard__Password` in your hosting environment’s secret settings.
3. Add the following to your existing `Program.cs`. Register ReSight before `builder.Build()` and enable its dashboard before `app.Run()`.

```csharp
using ReSight.AspNetCore;

// Alongside your existing service registrations
builder.Services.AddReSight();

var app = builder.Build();

app.UseReSightView(view => view.UseCredentials(login =>
{
    login.Username = Environment.GetEnvironmentVariable("ReSight__Dashboard__Username");
    login.Password = Environment.GetEnvironmentVariable("ReSight__Dashboard__Password");
}));

// Keep your existing middleware and endpoints here.
app.Run();
```

Restart your app and open `/ReSight.html` on its HTTPS address. If your project starts at `https://localhost:7043`, open `https://localhost:7043/ReSight.html`. Sign in, call an endpoint, then select a connection on the **Application map** to inspect the request.

## Select PostgreSQL in code

Set `ConnectionStrings__ReSight` in your hosting environment to an Npgsql connection string for an existing database. Replace the `AddReSight()` line above with this registration.

```csharp
builder.Services.AddReSight(options =>
{
    var connection = builder.Configuration.GetConnectionString("ReSight")
        ?? throw new InvalidOperationException("Set ConnectionStrings__ReSight.");
    options.Storage.UseConnectionString(ReSightDatabaseProvider.PostgreSql, connection);
});
```

![ReSight application map with incoming requests, an HTTP service, and a SQL Server database](https://raw.githubusercontent.com/Ethan0007/ReSight.App/9bfed0e532831ecc4401101a7e30ab8ba0dc3d6c/docs/images/application-map.png)

## Explore the features

- [Configure SMTP and create email alerts](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard.md#set-up-email-alerts)
- [Choose which request fields to capture](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard.md#choose-what-to-capture)
- [Show existing unit and integration test results](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard.md#publish-existing-ci-test-results)
- [Configure dashboard access](https://github.com/Ethan0007/ReSight.App/blob/main/docs/dashboard-admin.md)

Created by Joever E. Monceda. [GitHub repository](https://github.com/Ethan0007/ReSight.App) · [Report an issue](https://github.com/Ethan0007/ReSight.App/issues) · [MIT license](https://github.com/Ethan0007/ReSight.App/blob/main/LICENSE)

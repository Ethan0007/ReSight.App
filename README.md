# ReSight

ReSight shows what happens when a request reaches your ASP.NET Core app. Open a request to see its response, how long it took, and which databases or services it called.

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/request-trace-still.png">
  <img src="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/request-trace.svg" alt="A browser, mobile app, or another system calls the application. The 40 ms request includes a 26 ms HTTP call and a 5 ms SQL query.">
</picture>

## 1. Install ReSight

For an existing .NET 10 web app, install ReSight from the directory containing its `.csproj` once version 0.2.1 is available on nuget.org.

~~~sh
dotnet package add ReSight --version 0.2.1
~~~

## 2. Connect your database

In `Program.cs`, add `using ReSight.AspNetCore;` at the top. Register ReSight before `builder.Build()`.

~~~csharp
builder.Services.AddReSight();
~~~

If your app has one SQL Server `DbContext`, ReSight uses that database. Otherwise, set `ConnectionStrings__ReSight` to an existing SQL Server database in your hosting settings. ReSight creates its own telemetry tables there on startup. [Storage options](https://github.com/Ethan0007/ReSight.App/blob/main/docs/configuration.md#register-the-library)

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

Call an endpoint in your app. In **Application map**, select a connection to see its requests. For the full trace, open **All requests → Actions** beside the request. ReSight links the incoming request to its recorded SQL and HTTP calls and saves the trace in SQL Server.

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

LinkedIn · [Joever Monceda](https://www.linkedin.com/in/joever-monceda-55242779/)<br>
Medium · [Joever Monceda’s starter kit article](https://medium.com/@joever.monceda/new-net-core-vuejs-vuex-router-webpack-starter-kit-e94b6fdb7481)<br>
Twitter · [@\_EthanHunt07](https://twitter.com/_EthanHunt07)<br>
Facebook · [Ethan Hunt’s starter kit post](https://m.facebook.com/groups/215192935559397?view=permalink&id=688430418235644)


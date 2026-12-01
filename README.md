# ReSight

Use ReSight to follow requests from browsers, mobile apps, or other systems through your ASP.NET Core app. See the SQL and HTTP calls each request made, and open its trace when something fails.

![A browser, mobile app, or another system calls an application that connects to an external HTTP service and SQL Server. The example request takes 40 ms, including a 26 ms HTTP call and a 5 ms database query.][trace-illustration]

[Open the dashboard portal](#open-the-dashboard-portal) · [Trace a request](#trace-a-request-in-the-sample) · [Use the dashboard](#use-the-dashboard) · [Add ReSight to your app](#add-resight-to-your-own-app) · [Configure capture](#choose-what-to-capture) · [Set up email alerts](#set-up-email-alerts) · [Publish test results](#publish-existing-ci-test-results)

## Run the sample

On Windows, install the .NET 10 SDK and SQL Server Express LocalDB, then clone this repository. The sample uses the ReSight NuGet package included in `artifacts/feed`. You can open [ReSight.sln](ReSight.sln) in Visual Studio to explore the code.

### Open the dashboard portal

1. **Choose your own dashboard username and password.** Save them in your password manager. From the repository root, run the following in **PowerShell 7.2 or later**. Enter the values at the masked prompts so they stay out of your command history. Keep credentials out of source code, `appsettings.json`, `launchSettings.json`, and shared screenshots.

   ~~~powershell
   $env:Demo__AdminUsername = Read-Host 'Choose your dashboard username' -MaskInput
   $env:Demo__AdminPassword = Read-Host 'Enter your dashboard password' -MaskInput
   dotnet run --project samples/OrdersApi --launch-profile OrdersApi
   ~~~

2. **Open the portal.** When the app is listening, open [https://localhost:7284/ReSight.html](https://localhost:7284/ReSight.html) in your browser. On the Orders sign-in page, enter the credentials you chose and select **Sign in**. The application map opens after sign-in.
3. **End your session.** Select **Sign out** at the bottom of the sidebar. To stop the sample, press **Ctrl+C** in PowerShell and close that window to clear its environment variables. Supply the same username and password the next time you launch the sample from a new shell.

With the default development LocalDB, the sample creates an administrator for a new username. For an existing username it checks the stored password. To open the portal in a deployed app, go to `/ReSight.html` on that app’s HTTPS address and sign in with an account authorized by the host app.

## Trace a request in the sample

While signed in, open either endpoint in a new tab. Each one exercises a different dependency.

| Try this request | What the sample does | Connection to look for on the map |
| --- | --- | --- |
| [Read order 1](https://localhost:7284/orders/1) | Reads the seeded order from SQL Server. | **OrdersApi → sample SQL Server database** |
| [Get a shipping quote](https://localhost:7284/demo/quote) | Calls the local shipping endpoint through `HttpClient`. | **OrdersApi → Local shipping service** |

1. Return to **Application map**, choose **Today**, and leave **Live** on. Select a connection from the table above. Its label shows the call count and average duration for that period.
2. To inspect your database read, open **All requests**, enter `/orders/` in **Find**, and open **Actions** on the latest matching request. In **Trace details**, compare the incoming request’s duration with its **SQL command** entry.
3. To inspect the HTTP call, find `/demo/quote` in **All requests** and open its trace. The **Local shipping service** entry shows how long the app waited for the downstream response.

## Use the dashboard

Your map uses the names and routes recorded by your application. In this example playback, `POST /api/sync` returns HTTP 503. The latest-request orb turns red. Selecting it opens the trace and its warning log.

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/application-map.png">
  <img src="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/application-map.gif" alt="Application map playback. A request to POST /api/sync fails, the orb turns red, and Trace details shows HTTP 503 and a warning from the application.">
</picture>

**Identify the caller.** Select a node on the incoming side of your application to list its requests. ReSight groups callers by the headers it receives.

| Request headers | Map label |
| --- | --- |
| `Sec-Fetch-Mode` is present, including when both headers are present | **Web browser** |
| `traceparent` is present and `Sec-Fetch-Mode` is absent | **Upstream service** |
| Neither header is present | **HTTP client** |

For example, a native mobile app that sends neither header appears as **HTTP client**. If it adds a `traceparent` header, its requests appear as **Upstream service**.

Expand the left sidebar to see the tab names. Use **Period** to choose **Today**, the last **7**, **15** or **30** days, or **Custom dates**. **Tests** uses the deployed build ID. In the sample, **Sign out** is at the bottom of the sidebar.

| To do this | Open | What to do |
| --- | --- | --- |
| Find one request | **All requests** | Enter part of the route or the full trace ID in **Find**. Open **Actions** to see its timeline, HTTP result, duration and related calls. Choose **Load more** for the next page. |
| Compare endpoints | **Endpoints** | Compare **Requests**, **Failed** and **Avg. duration**, then open **Actions** on a route. ReSight discovers registered ASP.NET Core routes even before they receive traffic. |
| Inspect a database or HTTP dependency | **Integrations** | Open **Actions** beside a database or external service to list its calls. Open an individual call to see which incoming request triggered it. |
| Diagnose a failure | **Failures** | Open **Actions** on a failed request to see its HTTP result. Captured exceptions include their type and a safe summary. Try [the exception demo](https://localhost:7284/demo/exception) in the sample. |
| Find logs for a request | **Logs** | Search for a trace ID or logger category. The checkout example below emits a warning under `Orders.Checkout`. Open **Actions** to see the log alongside the request that produced it. |

### Arrange the map and watch traffic

- In **Normal**, choose **Left to right** or **Top to bottom**. Drag a node to move it. Each layout remembers your positions for the signed-in user in that browser. Use **Reset positions** to restore the layout, or **Fit map**, **Zoom in** and **Zoom out** to change the scale.
- Select a circle to see its events or a line to see calls between two nodes. A red line marks a connection with failures. In the right panel, switch between **Newest first** and **Oldest first**. With **Live** on, choose **Show latest** when new calls arrive.
- In **Intelligent**, select a response group, slow endpoint or activity bar to inspect its requests. Select the small orb for the latest request’s trace. A red orb indicates that request failed. If the idle screen appears, select **Open Intelligent View** to return. **Live** checks the visible map about every five seconds.

## How it works

- **Capture.** ReSight records the route, status, duration and trace ID of incoming requests. It uses the trace ID to link outgoing `HttpClient` and SQL Server calls to the request that made them.
- **Store.** A background worker writes telemetry in batches to the `ds` schema in your SQL Server database. Request bodies are excluded by default. For a selected endpoint, you can allowlist individual fields.
- **Explore.** The map groups calls for the selected period. Select a node or connection to inspect individual events. Choose **View → Intelligent** to see response codes, the slowest endpoints and recent failures.

## Add ReSight to your own app

Clone this repository and add the absolute path to its [artifacts/feed](artifacts/feed) directory as a NuGet source alongside nuget.org. From your .NET 10 app’s project directory, install the library.

~~~powershell
dotnet package add ReSight --version 0.1.0
~~~

### Register storage and email before building the app

In `Program.cs`, import `ReSight.AspNetCore`. After registering your SQL Server context, add the block below before `builder.Build()`. Replace the sample’s `OrdersDbContext` with your app’s context type. To store telemetry separately, set `ConnectionStrings__ReSight` to an existing SQL Server database where the app can create its schema and tables. The same block reads the SMTP settings used by email alerts.

~~~csharp
builder.Services.AddReSight(options =>
{
    var telemetry = builder.Configuration.GetConnectionString("ReSight");
    if (telemetry is null)
        options.Storage.UseDbContext<OrdersDbContext>();
    else
        options.Storage.UseConnectionString(ReSightDatabaseProvider.SqlServer, telemetry);

    var smtp = builder.Configuration.GetSection("ReSight:Email");
    options.Alerts.UseSmtp(email =>
    {
        email.Host = smtp["Host"] ?? "smtp.azurecomm.net";
        email.Port = smtp.GetValue("Port", 587);
        email.From = smtp["From"] ?? "alerts@example.com";
        email.UseStartTls = smtp.GetValue("UseStartTls", true);
        email.RequireAuthentication = smtp.GetValue("RequireAuthentication", true);
        if (email.RequireAuthentication)
        {
            email.UseCredentials(
                username: Environment.GetEnvironmentVariable("ReSight__Email__Username"),
                password: Environment.GetEnvironmentVariable("ReSight__Email__Password"));
        }
    });
});
~~~

### Enable the dashboard and sign-out after authentication

Place this block after your host configures authentication and authorization. The Orders sample already defines the `ReSightAdmin` policy and uses ASP.NET Core Identity. Its sign-out handler uses `Microsoft.AspNetCore.Identity` and redirects to the sample’s `/SignIn` page. In your app, use the policy, sign-in path and authentication handler that your host provides.

~~~csharp
if (app.Configuration.GetValue("ReSight:Dashboard:Enabled", true))
{
    app.UseReSightView(view =>
    {
        view.Path = "/ReSight.html";
        view.AuthorizationPolicy = "ReSightAdmin";
        view.SignOut = async context =>
        {
            var signIn = context.RequestServices.GetRequiredService<SignInManager<IdentityUser>>();
            await signIn.SignOutAsync();
            var returnUrl = context.Request.PathBase + view.Path;
            return Results.LocalRedirect($"{context.Request.PathBase}/SignIn{QueryString.Create("ReturnUrl", returnUrl)}");
        };
    });
}
~~~

Open `/ReSight.html` and sign in with an account authorized by your host app. In the sample, that account needs the `TelemetryAdmin` role. For a forgotten password in a deployed app, use the host’s account recovery process. To keep capture and alerts running with the dashboard hidden, set `ReSight__Dashboard__Enabled=false` and restart. [Complete sample Program.cs](samples/OrdersApi/Program.cs) · [Sample access policy](samples/OrdersApi/OrdersHost.cs)

## Choose what to capture

| Setting | How to use it |
| --- | --- |
| Log severity | Set `ReSight:MinimumLogLevel` to `Information`, `Warning` (default), or `Error` in appsettings. It sets the minimum severity of request-scoped `ILogger` events. Trace details include the category, event ID and level. |
| Retention | Set `ReSight:RetentionDays` to the number of days to keep request telemetry. The default is 30 days. |
| Dependency names | Set `ReSight:DependencyNames:shipping.example.com` to `Shipping API` to label newly recorded HTTP calls to that host. Calls made through `HttpClient` and SQL Server calls through `Microsoft.Data.SqlClient` are detected automatically inside a request. An email or payment provider using HTTP can appear here by hostname. SMTP traffic itself requires separate instrumentation. |

**Capture selected request fields.** On a minimal API endpoint, mark the body parameter with `[FromBody]` and allowlist the scalar properties you want to inspect. This example from the sample captures only `Region`.

~~~csharp
app.MapPost("/demo/order-preview", ([FromBody] PreviewInput input) => Results.Ok(input.ToPreview()))
   .WithReSightRequestFields(nameof(PreviewInput.Region));
~~~

Send a preview from PowerShell, then open **All requests → POST /demo/order-preview → Actions** to see `Region` in the trace. By default, ReSight omits body fields, headers, cookies, query strings and SQL command text.

~~~powershell
Invoke-RestMethod https://localhost:7284/demo/order-preview -Method Post -ContentType 'application/json' -Body '{"region":"West"}'
~~~

## Set up email alerts

**1. Configure the sender.** Get the SMTP host, port, authorized sender address and SMTP credentials from your email provider. For the Orders sample, stop the app, set the following in PowerShell 7.2 or later, then start it from that session. Replace the host and sender address with your provider’s values. In a deployment, supply the credentials through the app’s secret or environment settings and restart the app.

~~~powershell
$env:ReSight__Email__Host = 'smtp.example.com'
$env:ReSight__Email__Port = '587'
$env:ReSight__Email__From = 'alerts@example.com'
$env:ReSight__Email__UseStartTls = 'true'
$env:ReSight__Email__RequireAuthentication = 'true'
$env:ReSight__Email__Username = Read-Host 'SMTP username'
$env:ReSight__Email__Password = Read-Host 'SMTP password or provider key' -MaskInput
dotnet run --project samples/OrdersApi --launch-profile OrdersApi
~~~

**2. Verify delivery.** In **Alerts → Email sender**, enter your address in **Test recipient** and choose **Send test email**. Refresh **Delivery history** to check the outcome. If the panel reports missing credentials, set both SMTP environment variables and restart the app. Dashboard sign-in and telemetry capture still work while email delivery is unavailable.

**3. Create a rule.** In **Alerts → New rule**, name it `Checkout unavailable`. Choose `POST /demo/checkout`, **5xx · Server errors**, **1** matching request within **5** minutes and a **15**-minute cooldown. Enter your recipients separated by commas, keep **Enabled** checked, and choose **Save rule**. You can also target **All endpoints**, **4xx · Client errors**, or both status families.

**4. Trigger the sample alert.** Run the following command once. Checkout deliberately returns HTTP 503. Refresh **Delivery history** to inspect the queued email. To adjust the rule later, open its **Actions** and use **Preview matches** to check the selected period. **Pause** and **Enable** control future notifications.

~~~powershell
curl.exe -i -X POST https://localhost:7284/demo/checkout
~~~

## Publish existing CI test results

![Your CI job writes a TRX file. The reporter included in ReSight sends the results and build ID to the dashboard over HTTPS.][test-result-flow]

1. On the deployed app, set `ReSight__Tests__BuildId` to your build identifier. Set `ReSight__Tests__PublishToken` to a generated secret. Give the CI job the same secret as `RESIGHT_PUBLISH_TOKEN`.
2. Save the TRX output from your existing test step. After restoring the app project, run the reporter included in ReSight. Use the path to your app’s project in the first command. Set `BUILD_ID` to the app’s build ID, `CI_RUN_ID` to the job’s run identifier, and `DASHBOARD_URL` to the full HTTPS dashboard URL reachable from CI.

~~~powershell
$reporter = dotnet msbuild ./samples/OrdersApi/OrdersApi.csproj -getProperty:ReSightTestReporterPath
dotnet "$reporter" --url $env:DASHBOARD_URL --build $env:BUILD_ID --run $env:CI_RUN_ID --environment CI --suite Orders.Unit --kind unit --trx ./TestResults/unit.trx
~~~

3. For an integration suite, run the **publisher** again with its TRX file, suite name and `--kind integration`. Open **Quality → Tests → Deployed build** to review both suites. Use **Report history → Actions** for counts, duration and reported failed test names. **No report for build** means a configured suite has no matching report yet. [Try the sample tests locally](samples/OrdersApi/README.md#view-test-results)

## License

[![MIT license](https://img.shields.io/badge/License-MIT-yellow.svg)](https://github.com/Ethan0007/ReSight.App/blob/main/LICENSE)

Copyright © 2026 [Joever E. Monceda](https://github.com/Ethan0007) and ReSight contributors.

LinkedIn · [Joever Monceda](https://www.linkedin.com/in/joever-monceda-55242779/)<br>
Medium · [Joever Monceda’s starter kit article](https://medium.com/@joever.monceda/new-net-core-vuejs-vuex-router-webpack-starter-kit-e94b6fdb7481)<br>
Twitter · [@\_EthanHunt07](https://twitter.com/_EthanHunt07)<br>
Facebook · [Ethan Hunt’s starter kit post](https://m.facebook.com/groups/215192935559397?view=permalink&id=688430418235644)

[trace-illustration]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/request-trace.svg
[test-result-flow]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/test-result-flow.svg


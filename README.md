# ReSight

Use ReSight to follow requests from browsers, mobile apps, or other systems through your ASP.NET Core app. See the SQL and HTTP calls each request made, and open its trace when something fails.

![A browser, mobile app, or another system calls an application that connects to an external HTTP service and SQL Server. The example request takes 40 ms, including a 26 ms HTTP call and a 5 ms database query.][trace-illustration]

[Run the sample](#run-the-sample) · [Use the dashboard](#use-the-dashboard) · [Add ReSight to your app](#add-resight-to-your-own-app) · [Configure capture](#choose-what-to-capture) · [Set up email alerts](#set-up-email-alerts) · [Publish test results](#publish-existing-ci-test-results)

## Run the sample

On Windows, install the .NET 10 SDK and SQL Server Express LocalDB. Clone this repository and run the following command from its root. The sample uses the ReSight NuGet package included in `artifacts/feed`.

~~~powershell
dotnet run --project samples/OrdersApi --launch-profile OrdersApi
~~~

You can also open [ReSight.sln](ReSight.sln) in Visual Studio and start **OrdersApi**. On first launch, the sample creates its local database and a development account.

Open [the dashboard](https://localhost:7284/ReSight.html) and sign in as `orders-admin`. To get your generated password, run this command in a second PowerShell window.

~~~powershell
Get-Content (Join-Path $env:LOCALAPPDATA 'DotSight/OrdersApi/orders-admin.txt')
~~~

## Trace a request in the sample

1. While signed in, open [the shipping quote](https://localhost:7284/demo/quote) in a new tab. The Orders API makes an outgoing HTTP call to get the quote.
2. Return to **Application map**, choose **Today**, and make sure **Live** is on. Select the line from **OrdersApi** to **Local shipping service**. Its label shows the average duration and call count. The matching calls appear on the right.
3. Open a row’s **Actions** icon to see **Trace details**. Compare the duration of the incoming request with the time spent calling shipping.

## Use the dashboard

Your map uses the names and routes recorded by your application. In this example playback, `POST /api/sync` returns HTTP 503. The latest-request orb turns red. Selecting it opens the trace and its warning log.

<picture>
  <source media="(prefers-reduced-motion: reduce)" srcset="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/application-map.png">
  <img src="https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/application-map.gif" alt="Application map playback. A request to POST /api/sync fails, the orb turns red, and Trace details shows HTTP 503 and a warning from the application.">
</picture>

**Identify the caller.** On the map, select a caller on the incoming side of your application. ReSight groups requests by HTTP headers. A request with `Sec-Fetch-Mode` appears as **Web browser**. Otherwise, a request with `traceparent` appears as **Upstream service**. Other requests appear as **HTTP client**, including native mobile apps and API consumers that send neither header. These labels describe the request metadata. They cannot identify a specific app or device.

Expand the left sidebar to see the tab names. Use **Period** to choose **Today**, the last **7**, **15** or **30** days, or **Custom dates**. **Tests** uses the deployed build ID. In the sample, **Sign out** is at the bottom of the sidebar.

| To do this | Open | What to do |
| --- | --- | --- |
| Find one request | **All requests** | Enter part of the route or the full trace ID in **Find**. Open **Actions** to see its timeline, HTTP result, duration and related calls. Choose **Load more** for the next page. |
| Compare endpoints | **Endpoints** | Compare **Requests**, **Failed** and **Avg. duration**, then open **Actions** on a route. ReSight discovers registered ASP.NET Core routes even before they receive traffic. |
| Inspect a database or HTTP dependency | **Integrations** | Select the database or external service, open its **Actions**, then choose a call to inspect its trace. To try a SQL dependency in the sample, open [order 1](https://localhost:7284/orders/1) while signed in. |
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
dotnet package add ReSight.AspNetCore --version 0.1.0-local.34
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

Open `/ReSight.html` to view the dashboard. To keep capture and alerts running with the dashboard hidden, set `ReSight__Dashboard__Enabled=false` and restart. [Complete sample Program.cs](samples/OrdersApi/Program.cs) · [Sample access policy](samples/OrdersApi/OrdersHost.cs)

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

**2. Verify delivery.** In **Alerts → Email sender**, check the server and sender address. Enter your address in **Test recipient**, choose **Send test email**, then refresh **Delivery history** to see the outcome. Open the delivery’s **Actions** for attempts and the last error.

**3. Create a rule.** In **Alerts → New rule**, name it `Checkout unavailable`. Choose `POST /demo/checkout`, **5xx · Server errors**, **1** matching request within **5** minutes and a **15**-minute cooldown. Enter your recipients separated by commas, keep **Enabled** checked, and choose **Save rule**. You can also target **All endpoints**, **4xx · Client errors**, or both status families.

**4. Trigger the sample alert.** Run the following command once. Checkout deliberately returns HTTP 503. Refresh **Delivery history** to inspect the queued email. To adjust the rule later, open its **Actions** and use **Preview matches** to check the selected period. **Pause** and **Enable** control future notifications.

~~~powershell
curl.exe -i -X POST https://localhost:7284/demo/checkout
~~~

## Publish existing CI test results

![Your CI job writes a TRX file. ReSight.TestReporter sends the results and build ID to the dashboard over HTTPS.][test-result-flow]

1. On the deployed app, set `ReSight__Tests__BuildId` to your build identifier. Set `ReSight__Tests__PublishToken` to a generated secret. Give the CI job the same secret as `RESIGHT_PUBLISH_TOKEN`.
2. Keep your existing test step and save its TRX output. From the repository root, install the reporter and publish that file. Set `BUILD_ID` to the app’s build ID, `CI_RUN_ID` to the job’s run identifier, and `DASHBOARD_URL` to the full HTTPS dashboard URL reachable from CI.

~~~powershell
dotnet tool install ReSight.TestReporter --version 0.1.0-local.34 --tool-path ./.tools --configfile ./NuGet.Config
./.tools/resight-publish-tests --url $env:DASHBOARD_URL --build $env:BUILD_ID --run $env:CI_RUN_ID --environment CI --suite Orders.Unit --kind unit --trx ./TestResults/unit.trx
~~~

3. For an integration suite, run the **publisher** again with its TRX file, suite name and `--kind integration`. Open **Quality → Tests → Deployed build** to review both suites. Use **Report history → Actions** for counts, duration and reported failed test names. **No report for build** means a configured suite has no matching report yet. [Try the sample tests locally](samples/OrdersApi/README.md#view-test-results)

Software engineer **Joever E. Monceda** · [MIT license](LICENSE)

[trace-illustration]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/request-trace.svg
[test-result-flow]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/test-result-flow.svg


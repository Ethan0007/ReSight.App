# ReSight

Use ReSight to follow a request through your ASP.NET Core app, see which SQL or HTTP calls it made, and open the trace when something fails.

![Example trace of GET /demo/quote. The shipping HTTP call runs inside the Orders API request.][trace-illustration]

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

## Trace your first request

1. While signed in, open [the shipping quote](https://localhost:7284/demo/quote) in a new tab. The Orders API makes an outgoing HTTP call to get the quote.
2. Return to **Application map**, choose **Today**, and make sure **Live** is on. Select the line from **OrdersApi** to **Local shipping service**. Its label shows the average duration and call count. The matching calls appear on the right.
3. Open a row’s **Actions** icon to see **Trace details**. Compare the duration of the incoming request with the time spent calling shipping.

![Intelligent view of the sample app. Callers appear on the left, OrdersApi in the center, and its shipping and SQL Server dependencies on the right.][map-screenshot]

To try a database trace, open [order 1](https://localhost:7284/orders/1). To inspect an error, open [the exception demo](https://localhost:7284/demo/exception), then choose **Failures** and open the request’s **Actions**. The trace shows the exception type and a safe summary.

## How it works

- **Capture.** ReSight records the route, status, duration and trace ID of incoming requests. It uses the trace ID to link outgoing `HttpClient` and SQL Server calls to the request that made them.
- **Store.** A background worker writes telemetry in batches to the `ds` schema in your SQL Server database. Request bodies are excluded by default. For a selected endpoint, you can allowlist individual fields.
- **Explore.** The map groups calls for the selected period. Select a node or connection to inspect individual events. Choose **View → Intelligent** to see response codes, the slowest endpoints and recent failures.

## Add ReSight to your own app

Clone this repository and add the absolute path to its [artifacts/feed](artifacts/feed) directory as a NuGet source alongside nuget.org. From your .NET 10 app’s project directory, install the library.

~~~powershell
dotnet package add ReSight.AspNetCore --version 0.1.0-local.34
~~~

In `Program.cs`, use your existing authentication and SQL Server setup. The example grants dashboard access to users in the `TelemetryAdmin` role.

~~~csharp
using ReSight.AspNetCore;

// Before builder.Build(), after registering your SQL Server DbContext
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("ReSightAdmin", policy => policy.RequireRole("TelemetryAdmin"));
builder.Services.AddReSight();

// After builder.Build(), in the app's middleware pipeline
app.UseAuthentication();
app.UseAuthorization();
app.UseReSightView(view => view.AuthorizationPolicy = "ReSightAdmin");
~~~

Open `/ReSight.html` on your app. ReSight can use a single registered SQL Server context or a dedicated `ConnectionStrings:ReSight`. The database must exist and the account needs permission to create the ReSight schema and tables. [Database and dashboard configuration](samples/OrdersApi/README.md#database-and-dashboard-configuration)

## Set up email alerts

Configure your SMTP sender on the server. In **Alerts → New rule**, choose an endpoint, a status family such as **5xx**, a threshold, a time window and recipients. Use **Send test email** to check delivery. [Sample SMTP setup](samples/OrdersApi/README.md#configure-alerts)

## Publish existing CI test results

Point `ReSight.TestReporter` at the TRX file your CI job already produces. Give the publisher and the deployed app the same build ID, then open **Quality → Tests** to see that build’s unit and integration results. [Publisher setup and command](docs/configuration.md#publish-existing-ci-test-results)

![Your CI job writes a TRX file. ReSight.TestReporter sends the results and build ID to the dashboard over HTTPS.][test-result-flow]

Software engineer **Joever E. Monceda** · [MIT license](LICENSE)

[trace-illustration]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/request-trace.svg
[map-screenshot]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/orders-application-map.png
[test-result-flow]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/test-result-flow.svg


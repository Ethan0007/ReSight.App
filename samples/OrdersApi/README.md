# Run the Orders API

Open **OrdersApi.sln** in Visual Studio with .NET 10 and SQL Server Express LocalDB installed. Start the **OrdersApi** profile. The sample consumes ReSight.AspNetCore from the local workspace NuGet feed. The dashboard opens at **https://localhost:7284/ReSight.html**.

Use the three controls in the lower-right corner of either application map to fit the whole diagram, zoom in, or zoom out. Scroll the enlarged map to inspect its edges. **Fit map** keeps your saved node arrangement.

## Development sign-in

The first launch creates the local database, one order, and a user named **orders-admin** with the TelemetryAdmin role. Read its unique generated password in your own PowerShell session:

~~~powershell
Get-Content (Join-Path $env:LOCALAPPDATA 'DotSight/OrdersApi/orders-admin.txt')
~~~

To set your own credentials before first launch, supply Demo__AdminUsername and Demo__AdminPassword. Keep those settings for subsequent development launches if you selected a custom bootstrap account. Automatic bootstrap is limited to the default Windows LocalDB sample database in Development. Normal dashboard sign-in uses the host's ASP.NET Core Identity cookie and ReSightAdmin authorization policy.

Choose **Sign out** at the bottom of the sidebar to end the Orders session and return to sign-in. On a phone, expand the menu first. The circular-arrow button in the header refreshes the current view. The sample configures the optional `view.SignOut` handler in `Program.cs` and ReSight invokes it through an antiforgery-protected POST.

## CLI installation and startup

The repository includes the ReSight packages in `artifacts/feed`. NuGet resolves `ReSight.*` from that directory and can download third-party dependencies from nuget.org. From this sample directory, run these commands.

~~~powershell
dotnet restore OrdersApi.sln --configfile ../../NuGet.Config
dotnet run --launch-profile OrdersApi
~~~

For a different app, register the feed alongside nuget.org in the app's NuGet configuration, then install the library.

~~~powershell
dotnet nuget add source "<absolute path to artifacts/feed>" --name "ReSight local" --configfile NuGet.Config
dotnet package add ReSight.AspNetCore --version 0.1.0-local.34
~~~

Use a trusted development HTTPS certificate for normal browser sessions. On this workstation, a project user setting selects the matching installed .NET and ASP.NET Core 10.0.10 runtime pair. If Visual Studio reports that port 7284 is occupied, use the running dashboard or stop that sample process before starting another.

## Database and dashboard configuration

Program.cs registers ReSight and protects the dashboard. Both Orders and ReSight use SQL Server **(localdb)\MSSQLLocalDB**, database **DotSightOrdersDemo**, with Windows authentication. Orders creates dbo.Orders and seven Identity tables. ReSight creates five:

| Table | Purpose |
|---|---|
| ds.Telemetry | Requests, dependencies and logs with trace IDs |
| ds.Metadata | Route catalog, rules, sender settings and schema version |
| ds.AlertState | Cooldowns shared across running instances |
| ds.EmailOutbox | Queued emails, leases, retries and outcomes |
| ds.TestRun | Unit and integration test reports keyed by build, suite and CI attempt |

## View test results

Open **Quality → Tests**. The solution includes two xUnit projects. **Orders.Unit** checks which fields the order preview exposes. **Orders.Integration** starts Kestrel on a temporary loopback port and exercises the shipping and checkout endpoints through HTTP. You can run both from Visual Studio Test Explorer. To generate TRX files, run these commands from the repository root:

~~~powershell
dotnet test samples/tests/Orders.Unit --logger "trx;LogFileName=unit.trx" --results-directory artifacts/test-results
dotnet test samples/tests/Orders.Integration --logger "trx;LogFileName=integration.trx" --results-directory artifacts/test-results
~~~

The development dashboard uses the local build label `orders-demo-local`. Publish the saved files with the [local reporter](../../docs/configuration.md#publish-existing-ci-test-results), one with `--kind unit --suite Orders.Unit` and the other with `--kind integration --suite Orders.Integration`. Both should use the same build label and run ID. CI deployments should pass an immutable artifact ID.

To browse the sample data in Visual Studio, open **View → SQL Server Object Explorer** and expand **(localdb)\MSSQLLocalDB → Databases → DotSightOrdersDemo → Tables**. If the instance is missing, use **Add SQL Server** with Windows Authentication. Right-click `dbo.Orders` or `ds.Telemetry` and select **View Data**.

The sample defaults to options.Storage.UseDbContext<OrdersDbContext>(). To store telemetry in a different local SQL Server database, first create ReSightTelemetryDemo. Set its connection string and restart:

~~~powershell
$env:ConnectionStrings__ReSight = "Server=(localdb)\MSSQLLocalDB;Database=ReSightTelemetryDemo;Integrated Security=True;Encrypt=True;TrustServerCertificate=True"
~~~

Program.cs will call options.Storage.UseConnectionString(ReSightDatabaseProvider.SqlServer, connectionString). Configure ReSight__Dashboard__Enabled=false to hide the page and its APIs while keeping collection and alert evaluation active. Production applications provide their normal authentication, database provisioning and persistent SQL Server connection.

## Make sample requests

While signed in, visit /orders/1 for a successful database read, /orders/404404 for a 404, and /demo/quote for a call to the local shipping service. In Development the following request intentionally returns 503:

~~~powershell
curl.exe -X POST https://localhost:7284/demo/checkout
~~~

To try automatic exception capture, sign in and visit `/demo/exception` in Development. This endpoint throws a NullReferenceException without logging it. In **Failures**, open its **Actions** icon to see the exception type and safe summary. The `/demo/checkout` endpoint demonstrates a status-only 503.

In **Application map**, select a caller circle to see its requests, a backend circle to see incoming requests, or a dependency circle to see calls to that dependency. Selecting a connection narrows the list to that pair. Choose **View trace details** in the **Actions** column to open the trace dialog. Endpoints includes registered routes with zero calls. POST /demo/order-preview accepts JSON with Region and Password. Only Region is allowlisted for capture.

The **Live** switch on the right checks for updates about every five seconds while the map is visible. It starts on for **Today**. A connection briefly thickens when new failures arrive. Select its **!** to inspect failures for the selected period. An open request list keeps its place until you choose **Show latest**.

Drag a circle to arrange the map, or focus it and use the arrow keys. Each layout remembers its own positions in the current browser for the signed-in user. **Reset positions** restores the active layout's automatic arrangement. Click a circle or connection to open its requests in the right-hand panel. Sort by date using **Newest first** (the default) or **Oldest first**. Request lists load 100 records at a time. Press Escape or use the close button to return to the map. In **Endpoints** and **Integrations**, use the **Actions** icon on a row to open related events in a dialog.

In **Application map**, choose **View → Intelligent**. Select a response group, endpoint or activity bar to inspect its requests. The three slowest endpoints are ranked by their 95th-percentile request duration. Failure analysis shows which route accounts for the most failed requests and compares the overall failure rate with the preceding interval of equal duration. The activity chart divides elapsed time into 24 intervals. Signals are computed in the local ReSight database and refresh about every 15 seconds in Live mode. On a narrow screen, choose **Signals** beside **Map**.

An empty period or 60 seconds without observed incoming traffic during live monitoring brings up the amber standby orb. Select **Open Intelligent View** to inspect the period. Incoming activity also wakes the display. Reduced-motion preferences keep the orb still. Choose **Normal** to return to the saved orientation and node positions.

The rotating orb at the upper left shows the most recently recorded request for the selected service and period. It turns soft red for a failed request and returns to amber when the latest request succeeds. Select the orb or its card to open Trace details. With **Live** on, each refresh that detects arrivals pulses the orb once and slides in the newest request card. With Live off, use **Refresh** to update the card.

## Configure alerts

The sample uses authenticated SMTP. Set `ReSight:Email:Host`, `Port`, `UseStartTls` and `From` in the host configuration. Use a sender address authorized by your provider. Inject `ReSight__Email__Username` and `ReSight__Email__Password` into the app process through your deployment's environment settings. Restart the application after changing them. To try this locally, start the sample from the same PowerShell 7 session:

~~~powershell
$env:ReSight__Email__Username = Read-Host 'SMTP username'
$env:ReSight__Email__Password = Read-Host 'SMTP password or provider key' -MaskInput
dotnet run --launch-profile OrdersApi
~~~

**Alerts → Email sender** shows the effective connection and lets an administrator edit the sender address. The backend controls the host, port and STARTTLS when authentication is required. An anonymous relay can also have its connection edited in this dialog. On upgrade, ReSight removes the old credential fields from the current application's stored SMTP profile. Before upgrading an installation that used dashboard-managed credentials, set the environment variables and the matching SMTP host, port and STARTTLS on each instance.

Use **Send test email** with your own address. Under **New rule**, select POST /demo/checkout, choose 5xx, set one matching response in five minutes and a 15-minute cooldown. Select recipients and enable the rule. Preview matches counts responses in the selected date range. The delivery list shows attempts and outcomes.

## Name HTTP dependencies in production

`DependencyNames` gives outgoing HTTP calls friendly names in newly captured telemetry. The key is the destination hostname without a scheme, port or path. Unmapped hosts appear by hostname. The sample maps `localhost` only in `appsettings.Development.json`. In production, supply your own mapping in `appsettings.Production.json`:

~~~json
{
  "ReSight": {
    "DependencyNames": {
      "shipping.example.com": "Shipping API",
      "payments.example.com": "Payment gateway"
    }
  }
}
~~~

# Run the Orders API

Open **OrdersApi.sln** in Visual Studio with the .NET 10 SDK and SQL Server Express LocalDB installed. The sample consumes `ReSight` from the local workspace NuGet feed.

Use the three controls in the lower-right corner of either application map to fit the whole diagram, zoom in, or zoom out. Scroll the enlarged map to inspect its edges. **Fit map** keeps your saved node arrangement.

## Development sign-in

In PowerShell 7.2 or later, set the dashboard credentials and start the sample from the repository root.

~~~powershell
$env:ReSight__Dashboard__Username = Read-Host 'Dashboard username'
$env:ReSight__Dashboard__Password = Read-Host 'Dashboard password' -MaskInput
dotnet run --project samples/OrdersApi --launch-profile OrdersApi
~~~

Open the HTTPS address printed at startup and append `/ReSight.html`. The supplied profile uses [https://localhost:7284/ReSight.html](https://localhost:7284/ReSight.html). Sign in with the values you entered. **Sign out** is at the bottom of the sidebar.

## CLI installation and startup

The local ReSight package is in `artifacts/feed`. To build it from source, run `.\Build-Local.ps1` from the repository root. To restore separately from this sample directory, run the following command.

~~~powershell
dotnet restore OrdersApi.sln --configfile ../../NuGet.Config
~~~

For an existing application, follow [Install ReSight in your app](../../README.md#1-install-resight).

Use a trusted development HTTPS certificate for normal browser sessions. On this workstation, a project user setting selects the matching installed .NET and ASP.NET Core 10.0.10 runtime pair. If Visual Studio reports that port 7284 is occupied, use the running dashboard or stop that sample process before starting another.

## Database and dashboard configuration

Program.cs registers ReSight and protects the dashboard. Both Orders and ReSight use SQL Server **(localdb)\MSSQLLocalDB** with Windows authentication. The database name is the `Database` value in `ConnectionStrings:Orders` in [appsettings.json](appsettings.json). Orders creates dbo.Orders and seven Identity tables. ReSight creates five:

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

To browse the sample data in Visual Studio, open **View → SQL Server Object Explorer**, expand **(localdb)\MSSQLLocalDB → Databases**, and open **Tables** under the configured Orders database. If the instance is missing, use **Add SQL Server** with Windows Authentication. Right-click `dbo.Orders` or `ds.Telemetry` and select **View Data**.

The sample defaults to options.Storage.UseDbContext<OrdersDbContext>(). To store telemetry in a different local SQL Server database, first create ReSightTelemetryDemo. Set its connection string and restart:

~~~powershell
$env:ConnectionStrings__ReSight = "Server=(localdb)\MSSQLLocalDB;Database=ReSightTelemetryDemo;Integrated Security=True;Encrypt=True;TrustServerCertificate=True"
~~~

To store the same sample’s telemetry in PostgreSQL, set `ReSight__Storage__Provider` to `PostgreSql` and `ConnectionStrings__ReSight` to a PostgreSQL connection string. The sample still uses LocalDB for its Orders data. Restart the app after setting the values. Set `ReSight__Dashboard__Enabled=false` to hide the dashboard and keep collecting telemetry.

To run the PostgreSQL integration test, set `RESIGHT_TEST_POSTGRES` to a connection string for a test server with permission to create databases. The test creates and drops its own uniquely named database. Run the following from the repository root after building the local package:

~~~sh
dotnet test samples/tests/Orders.Integration --filter FullyQualifiedName~PostgreSqlTests
~~~

## Make sample requests

Visit `/demo/quote` for a call to the local shipping service. The sample’s separate Orders account at `/SignIn` protects `/orders/1` and `/demo/exception`. To provision an Orders user for those endpoints, set `Demo__AdminUsername` and `Demo__AdminPassword` and run the sample with `-- --init-demo` in Development. The dashboard uses only its two environment variables. In Development the following request intentionally returns 503:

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

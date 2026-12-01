# ReSight

ReSight is a self-hosted telemetry library for ASP.NET Core on .NET 10. Open its application map to follow a request from its caller through your service to SQL Server or an outgoing HTTP call. Select a request to inspect its duration, response status and captured exceptions.

**Software engineer** — Joever E. Monceda  
**License** — [MIT](LICENSE)

## Run the sample

On Windows with the .NET 10 SDK and SQL Server Express LocalDB installed, run `.\Build-Local.ps1` from the repository root. It creates the local NuGet packages in `artifacts/feed` and restores the Orders API sample against that feed.

Open [ReSight.sln](ReSight.sln) in Visual Studio, select **OrdersApi** as the startup project and run the **OrdersApi** launch profile. Sign in at [the local dashboard](https://localhost:7284/ReSight.html). The [sample guide](samples/OrdersApi/README.md) explains how to retrieve your local account password and generate requests.

## Packages

| Package | Purpose |
| --- | --- |
| `ReSight.AspNetCore` | Adds request capture, SQL Server storage, the dashboard and email alerts to your app. |
| `ReSight.TestReporter` | Provides the `resight-publish-tests` command for uploading existing CI test results. |

The library stores telemetry and dashboard data in `ds.Telemetry`, `ds.Metadata`, `ds.AlertState`, `ds.EmailOutbox` and `ds.TestRun`.

## Upgrading from the DotSight local preview

Replace the package reference with `ReSight.AspNetCore`, import `ReSight.AspNetCore`, and use `AddReSight()` and `UseReSightView()`. The default dashboard path is `/ReSight.html`. Register the `ReSightAdmin` authorization policy or pass the name of your existing policy to `UseReSightView`.

Before starting the renamed app, move your `DotSight` configuration section and environment settings to `ReSight` (including dashboard access, SMTP and test publishing). If you use a dedicated connection string, rename its key to `ConnectionStrings:ReSight` and keep its value. Use the same application name, environment and database to read existing telemetry. For CI, install `ReSight.TestReporter` and switch to `resight-publish-tests` and the `RESIGHT_` environment variable prefix.

## Register the library

Call builder.Services.AddReSight() after registering a SQL Server DbContext. A single context is discovered automatically. With multiple contexts choose options.Storage.UseDbContext<T>(), or use options.Storage.UseConnectionString(ReSightDatabaseProvider.SqlServer, connectionString). Set ReSight:ApplicationName to a stable identifier across replicas. Use a different application name or environment to isolate telemetry. The SQL database must already exist and the account must be able to create the ds schema, tables and indexes during installation. Schema upgrades use a database application lock.

Use app.UseReSightView(view => view.AuthorizationPolicy = "ReSightAdmin") after authentication and authorization. The host must define this policy. Omitting the call keeps capture and alerts active. The page and APIs are served from the same protected route. State changes require an antiforgery token.

## Captured data

The library collects HTTP method, route template, final response status, duration and trace identifiers. SQL Server operations through Microsoft.Data.SqlClient and outgoing System.Net.Http calls made inside a request are linked to that request. Browser and upstream caller labels reflect request metadata. Browser page timing, SMTP commands and providers using other transports need separate instrumentation. Database text, query strings, headers, cookies and unstructured log messages are excluded. Captured ILogger events include category, severity, event ID and exception type. Configure ReSight:MinimumLogLevel (default Warning) and ReSight:RetentionDays (default 30). For selected minimal API endpoints, WithReSightRequestFields accepts explicitly allowed scalar properties of a parameter marked [FromBody]. Review allowlisted fields for personal data before enabling them.

Trace details shows the CLR exception type and a built-in summary when an exception reaches the request pipeline or an ASP.NET Core exception handler observed by ReSight. Capture works independently of log levels. ReSight stores only the type in the nullable ExceptionType column of ds.Telemetry. Raw exception messages, inner exceptions, stack traces and Exception.Data are excluded. Exceptions caught and handled privately inside application code are outside request-level capture.

## Email alerts

For authenticated SMTP, configure `ReSight:Email:Host`, `Port`, `From`, `UseStartTls=true` and `RequireAuthentication=true` on the server. Supply the username and password through the process environment variables `ReSight__Email__Username` and `ReSight__Email__Password`. The sample passes both environment values to `email.UseCredentials(username, password)` inside `UseSmtp`. Hosts can also use the default lookup of those same environment variables. Restart each instance after changing its credentials. Configure the trusted SMTP host and port on the backend as well. The dashboard shows the sender settings and allows changing the sender address. Anonymous relay deployments can edit the connection in the dashboard.

In Alerts, select an endpoint or all endpoints, status family, rolling window, threshold, cooldown and recipients. Evaluation uses incoming request status and ingestion time per service and endpoint. Opening an alert and queuing its recipients happen in one SQL transaction. Delivery uses leases, retries and a bounded send timeout. SMTP acceptance followed by a worker crash can cause duplicate delivery. Applications can supply their own IReSightEmailSender through options.Alerts.UseEmailSender<T>().

Capture is buffered in memory and avoids synchronously writing to SQL on request threads. A bounded buffer can drop observations under load or during outages; the dashboard shows this count for the current instance. An abrupt process termination can lose unflushed observations.

## Publish existing CI test results

Open **Quality → Tests** to see results for the build serving the dashboard. The publisher reads TRX artifacts produced by your existing unit and integration jobs. Installing ReSight or opening the dashboard never starts a test run.

1. Set `ReSight__Tests__BuildId` on the application to the immutable ID of the deployed artifact. Pass that same ID to the publisher. An artifact digest or a commit SHA plus build number works across deployment promotions.
2. Optionally declare expected suites in host configuration, for example `"Tests": { "Suites": { "Orders.Unit": "Unit", "Orders.Integration": "Integration" } }` under `ReSight`. Use the same suite names and kinds when publishing. A configured suite shows **No report for build** until a matching report arrives. **Unknown** means ReSight has insufficient evidence to determine the result.
3. Generate a random secret and supply the same value through the server's `ReSight__Tests__PublishToken` and the CI secret `RESIGHT_PUBLISH_TOKEN`. Publishing is disabled until the server has a token. Use a reachable HTTPS dashboard address and configure trusted forwarded headers if TLS terminates at a reverse proxy.
4. Install the publisher from your local feed on the CI agent. From this repository root, run the following commands in PowerShell. The publish example assumes the existing job has saved `TestResults/unit.trx` and supplies `BUILD_ID` and `CI_RUN_ID` as environment variables.

~~~powershell
dotnet tool install ReSight.TestReporter --version 0.1.0-local.34 --tool-path ./.tools --configfile ./NuGet.Config
./.tools/resight-publish-tests --url https://localhost:7284/ReSight.html --build $env:BUILD_ID --run $env:CI_RUN_ID --environment CI --suite Orders.Unit --kind unit --trx ./TestResults/unit.trx
~~~

Run the publish step after the existing test step, including when that step fails and produces a TRX file. Preserve the original test exit status and deployment gates. If your runner currently emits console output only, enable its TRX reporter on that same invocation. For VSTest, add `--logger trx` to the existing test command. For Microsoft.Testing.Platform with the TRX report extension, use `--report-trx`.

The publisher uses the CI agent's trusted certificates. For a private CA or a local self-signed development certificate, set `RESIGHT_CA_CERTIFICATE` to the path of its public certificate on the agent. This trust setting is scoped to the publisher process. HTTPS hostname and validity checks still apply.

Publish each suite separately and classify it explicitly with `--kind unit` or `--kind integration`. Repeat `--trx` to combine separate report files belonging to one suite and attempt. Reposting the same report is safe. Supply a new `--attempt` for a real rerun, and an optional `--report-url` for a permanent HTTPS link to CI. Only publish from trusted CI jobs. Use a link without embedded credentials or access tokens.

**Deployed build** shows the latest reported result for each matching suite. **Report history** includes earlier builds and attempts, 25 per page. Open a row's **Actions** to see counts, duration, the original test environment and up to 50 distinct failed method names when available. The reporter omits test arguments, output, attachments and stack traces. Reports persist separately from telemetry retention in `ds.TestRun`. Deployments with the same application name, service name and ReSight database share reports. With separate databases, publish the saved artifact to each destination that needs it.

## Package locally

Run ./Build-Local.ps1 from PowerShell to build, pack and restore the sample using the workspace feed. Use a new local version when publishing modified package contents, then update the sample PackageReference to match. Nothing is pushed to a public registry.


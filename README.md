# ReSight

Use ReSight to follow requests from browsers, mobile apps, or other systems through your ASP.NET Core app. See the SQL and HTTP calls each request made, and open its trace when something fails.

![A browser, mobile app, or another system calls an application that connects to an external HTTP service and SQL Server. The example request takes 40 ms, including a 26 ms HTTP call and a 5 ms database query.][trace-illustration]

[Install ReSight](#install-resight-in-your-app) · [Configure storage](#configure-storage) · [Set up the admin login](#set-up-the-admin-username-and-password) · [Open the dashboard](#open-the-dashboard-portal) · [Use the dashboard](#use-the-dashboard) · [Set up email alerts](#set-up-email-alerts) · [Publish test results](#publish-existing-ci-test-results)

## Install ReSight in your app

ReSight runs inside your existing ASP.NET Core app targeting .NET 10. You need the .NET 10 SDK to install the package, an existing SQL Server database for telemetry, and an authentication scheme your users can sign in with to open the dashboard.

1. Download [ReSight.0.1.1.nupkg](https://raw.githubusercontent.com/Ethan0007/ReSight.App/f9632468b5ab73fa909f25e0980b95b5cfe9e79b/artifacts/feed/ReSight.0.1.1.nupkg). Save the file in a folder called `packages-local` beside your solution.
2. Register that folder as a package source. If your solution already has a `NuGet.Config`, add the `<add>` line below inside its existing `<packageSources>`. Otherwise, save this as `NuGet.Config` beside the folder.

   ~~~xml
   <configuration>
     <packageSources>
       <add key="ReSight local" value="./packages-local" />
     </packageSources>
   </configuration>
   ~~~

3. Install the package from the directory containing your **web app’s** `.csproj`.

   ~~~sh
   dotnet package add ReSight --version 0.1.1
   ~~~

NuGet restores ReSight’s dependencies from your usual sources. If you use package source mapping, map the exact ID `ReSight` to `ReSight local`. For CI builds, include the package folder and config in your checkout or put the same package in your team’s NuGet feed.

## Configure storage

Add `using ReSight.AspNetCore;` at the top of your existing `Program.cs`. Register ReSight after your database services and before `builder.Build()`.

~~~csharp
builder.Services.AddReSight();
~~~

Use the storage option that matches your app.

| Your app uses | What to configure |
| --- | --- |
| One EF Core `DbContext` backed by SQL Server | The registration above discovers the context and uses its database. |
| Multiple registered contexts | Replace the registration with `builder.Services.AddReSight(options => options.Storage.UseDbContext<AppDbContext>());` and substitute your SQL Server context type. |
| A connection string, with or without EF Core | Keep `AddReSight()` and set `ConnectionStrings__ReSight` in your deployment’s secret settings to the SQL Server connection string. It takes precedence over automatic context discovery. |

ReSight creates and upgrades its own tables under the `ds` schema. Give its database account permission to create the schema, tables and indexes and to read and write telemetry. Your app’s EF migrations stay independent.

## Set up dashboard access

Use your app’s existing sign-in and an authorization policy for the people who may read telemetry. For example, if your app uses roles, add this policy to its authorization setup before `builder.Build()` and grant the `TelemetryAdmin` role to the intended users. If you already have a suitable policy, use its name in `view.AuthorizationPolicy` below.

~~~csharp
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("ReSightAdmin", policy => policy.RequireRole("TelemetryAdmin"));
~~~

Map the dashboard after your existing `app.UseAuthentication()` and `app.UseAuthorization()` calls and before `app.Run()`.

~~~csharp
if (app.Configuration.GetValue("ReSight:Dashboard:Enabled", true))
{
    app.UseReSightView(view =>
    {
        view.Path = "/ReSight.html";
        view.AuthorizationPolicy = "ReSightAdmin";
    });
}
~~~

### Set up the admin username and password

1. **Choose the admin account in your existing app.** In your app’s user administration or registration flow, create a user and set their username and password, or invite them to choose their own password. If they already have an account, use their current login.
2. **Grant dashboard access.** In your app’s admin tools, create the `TelemetryAdmin` role if needed and assign it to that account. This is the role checked by the `ReSightAdmin` policy above. If your app uses SSO, assign the role or claim through your identity provider and use the usual SSO login.
3. **Verify the login.** Sign out and sign back in to refresh the account’s claims, then open `/ReSight.html` on your app. Use your app’s password-reset flow if the admin forgets their password.

For an ASP.NET Core Identity app without a user administration screen, follow [Create a dashboard admin from the command line](docs/dashboard-admin.md). It shows where to enter the username and password privately and how to assign the role.

ReSight uses your app’s sign-in session for the page and its telemetry APIs. For a **Sign out** action in the sidebar, set `view.SignOut` to your host’s sign-out handler. [ASP.NET Core Identity sign-out example](samples/OrdersApi/Program.cs)

## Open the dashboard portal

1. Start **your app** and find its HTTPS address in the startup output (`Now listening on: https://localhost:...`) or in the active launch profile in `Properties/launchSettings.json`. The port depends on your project’s hosting settings. If the configured port is already in use, choose an available HTTPS port in those settings and restart the app.
2. Append `/ReSight.html` to that address. For example, **if your app listens on** `https://localhost:7043`, open `https://localhost:7043/ReSight.html`. In a deployment, use the app’s public HTTPS address and any path prefix, such as `https://apps.example.com/billing/ReSight.html`.
3. Sign in with an account that satisfies the configured policy. If you get **403 Forbidden**, check the account’s role or claims against that policy.
4. Call one of your app’s endpoints that normally reads from SQL Server or calls another service. In **Application map**, choose **Today** and refresh after the request completes. Open **All requests**, search for the route, and select **Actions** to see its trace and recorded dependencies.

To hide the dashboard while capture and alerts continue, set `ReSight__Dashboard__Enabled=false` and restart your app.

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

Expand the left sidebar to see the tab names. Use **Period** to choose **Today**, the last **7**, **15** or **30** days, or **Custom dates**. **Tests** uses the deployed build ID. If you configured a sign-out handler, **Sign out** appears at the bottom of the sidebar.

| To do this | Open | What to do |
| --- | --- | --- |
| Find one request | **All requests** | Enter part of the route or the full trace ID in **Find**. Open **Actions** to see its timeline, HTTP result, duration and related calls. Choose **Load more** for the next page. |
| Compare endpoints | **Endpoints** | Compare **Requests**, **Failed** and **Avg. duration**, then open **Actions** on a route. ReSight discovers registered ASP.NET Core routes even before they receive traffic. |
| Inspect a database or HTTP dependency | **Integrations** | Open **Actions** beside a database or external service to list its calls. Open an individual call to see which incoming request triggered it. |
| Diagnose a failure | **Failures** | Open **Actions** on a failed request to see its HTTP result. Captured exceptions include their type and a safe summary. |
| Find logs for a request | **Logs** | Search for a trace ID or logger category. Open **Actions** to see the log alongside the request that produced it. |

### Arrange the map and watch traffic

- In **Normal**, choose **Left to right** or **Top to bottom**. Drag a node to move it. Each layout remembers your positions for the signed-in user in that browser. Use **Reset positions** to restore the layout, or **Fit map**, **Zoom in** and **Zoom out** to change the scale.
- Select a circle to see its events or a line to see calls between two nodes. A red line marks a connection with failures. In the right panel, switch between **Newest first** and **Oldest first**. With **Live** on, choose **Show latest** when new calls arrive.
- In **Intelligent**, select a response group, slow endpoint or activity bar to inspect its requests. Select the small orb for the latest request’s trace. A red orb indicates that request failed. If the idle screen appears, select **Open Intelligent View** to return. **Live** checks the visible map about every five seconds.

## How it works

- **Capture.** ReSight records the route, status, duration and trace ID of incoming requests. It uses the trace ID to link outgoing `HttpClient` and SQL Server calls to the request that made them.
- **Store.** A background worker writes telemetry in batches to the `ds` schema in your SQL Server database. Request bodies are excluded by default. For a selected endpoint, you can allowlist individual fields.
- **Explore.** The map groups calls for the selected period. Select a node or connection to inspect individual events. Choose **View → Intelligent** to see response codes, the slowest endpoints and recent failures.

For a working example with SQL Server, HTTP calls and sign-in, see the [Orders API sample guide](samples/OrdersApi/README.md).


## Choose what to capture

| Setting | How to use it |
| --- | --- |
| Log severity | Set `ReSight:MinimumLogLevel` to `Information`, `Warning` (default), or `Error` in appsettings. It sets the minimum severity of request-scoped `ILogger` events. Trace details include the category, event ID and level. |
| Retention | Set `ReSight:RetentionDays` to the number of days to keep request telemetry. The default is 30 days. |
| Dependency names | Set `ReSight:DependencyNames:shipping.example.com` to `Shipping API` to label newly recorded HTTP calls to that host. Calls made through `HttpClient` and SQL Server calls through `Microsoft.Data.SqlClient` are detected automatically inside a request. An email or payment provider using HTTP can appear here by hostname. SMTP traffic itself requires separate instrumentation. |

**Capture selected request fields.** On an existing minimal API endpoint, mark the body parameter with `[FromBody]` from `Microsoft.AspNetCore.Mvc`. Chain `WithReSightRequestFields` onto the route and allowlist individual scalar properties. For example, an endpoint accepting a `PreviewInput` body can record its `Region` field.

~~~csharp
app.MapPost("/preview", ([FromBody] PreviewInput input) => Results.Ok(input.Region))
   .WithReSightRequestFields(nameof(PreviewInput.Region));
~~~

Send a request to your endpoint, then open **All requests → Actions** on its row to inspect the selected fields. By default, ReSight omits body fields, headers, cookies, query strings and SQL command text.

## Set up email alerts

**1. Configure the sender.** Get the SMTP settings and an authorized sender address from your email provider. ReSight reads the following environment variables from the host app. For local development, set them in PowerShell 7.2 or later, replace the example values, and start your app from that session. In a deployment, inject the credentials through your host’s secret settings and restart the app. [Explicit SMTP configuration in Program.cs](samples/OrdersApi/Program.cs)

~~~powershell
$env:ReSight__Email__Host = 'smtp.example.com'
$env:ReSight__Email__Port = '587'
$env:ReSight__Email__From = 'alerts@example.com'
$env:ReSight__Email__UseStartTls = 'true'
$env:ReSight__Email__RequireAuthentication = 'true'
$env:ReSight__Email__Username = Read-Host 'SMTP username'
$env:ReSight__Email__Password = Read-Host 'SMTP password or provider key' -MaskInput
~~~

**2. Verify delivery.** In **Alerts → Email sender**, enter your address in **Test recipient** and choose **Send test email**. Refresh **Delivery history** to check the outcome. If the panel reports missing credentials, set both SMTP environment variables and restart the app. Dashboard sign-in and telemetry capture still work while email delivery is unavailable.

**3. Create a rule.** In **Alerts → New rule**, choose a route in your app or **All endpoints**. For example, name the rule `Server errors`, select **5xx · Server errors**, and set **1** matching request within **5** minutes with a **15**-minute cooldown. Enter your recipients separated by commas, keep **Enabled** checked, and choose **Save rule**. You can also select **4xx · Client errors** or both status families.

**4. Check the rule.** Open its **Actions** and select **Preview matches** to check requests in the selected period. When new traffic meets the threshold, check **Delivery history** for the email outcome. **Pause** and **Enable** control future notifications.

## Publish existing CI test results

![Your CI job writes a TRX file. The reporter included in ReSight sends the results and build ID to the dashboard over HTTPS.][test-result-flow]

1. On the deployed app, set `ReSight__Tests__BuildId` to your build identifier. Set `ReSight__Tests__PublishToken` to a generated secret. Give the CI job the same secret as `RESIGHT_PUBLISH_TOKEN`.
2. Save the TRX output from your existing test step. After restoring the app project, run the reporter included in ReSight. Use the path to your app’s project in the first command. Set `BUILD_ID` to the app’s build ID, `CI_RUN_ID` to the job’s run identifier, and `DASHBOARD_URL` to the full HTTPS dashboard URL reachable from CI.

~~~powershell
$reporter = dotnet msbuild ./src/MyApp/MyApp.csproj -getProperty:ReSightTestReporterPath
dotnet "$reporter" --url $env:DASHBOARD_URL --build $env:BUILD_ID --run $env:CI_RUN_ID --environment CI --suite MyApp.Unit --kind unit --trx ./TestResults/unit.trx
~~~

3. For an integration suite, run the **publisher** again with its TRX file, suite name and `--kind integration`. Open **Quality → Tests → Deployed build** to review both suites. Use **Report history → Actions** for counts, duration and reported failed test names. **No report for build** means a configured suite has no matching report yet. [Try the sample tests locally](samples/OrdersApi/README.md#view-test-results)

## License

[![MIT license](https://img.shields.io/badge/License-MIT-yellow.svg)](https://github.com/Ethan0007/ReSight.App/blob/main/LICENSE)

Copyright © 2026 [Joever E. Monceda](https://github.com/Ethan0007) (ReSight Creator).

LinkedIn · [Joever Monceda](https://www.linkedin.com/in/joever-monceda-55242779/)<br>
Medium · [Joever Monceda’s starter kit article](https://medium.com/@joever.monceda/new-net-core-vuejs-vuex-router-webpack-starter-kit-e94b6fdb7481)<br>
Twitter · [@\_EthanHunt07](https://twitter.com/_EthanHunt07)<br>
Facebook · [Ethan Hunt’s starter kit post](https://m.facebook.com/groups/215192935559397?view=permalink&id=688430418235644)

[trace-illustration]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/request-trace.svg
[test-result-flow]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/test-result-flow.svg


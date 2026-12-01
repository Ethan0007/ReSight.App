# ReSight dashboard guide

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

Expand the left sidebar to see the tab names. Use **Period** to choose **Today**, the last **7**, **15** or **30** days, or **Custom dates**. **Tests** uses the deployed build ID. With the environment login, **Sign out** is at the bottom of the sidebar.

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

**1. Configure the sender.** Get the SMTP settings and an authorized sender address from your email provider. ReSight reads the following environment variables from the host app. For local development, set them in PowerShell 7.2 or later, replace the example values, and start your app from that session. In a deployment, inject the credentials through your host’s secret settings and restart the app. [Explicit SMTP configuration in Program.cs](../samples/OrdersApi/Program.cs)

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

3. For an integration suite, run the **publisher** again with its TRX file, suite name and `--kind integration`. Open **Quality → Tests → Deployed build** to review both suites. Use **Report history → Actions** for counts, duration and reported failed test names. **No report for build** means a configured suite has no matching report yet. [Try the sample tests locally](../samples/OrdersApi/README.md#view-test-results)

[test-result-flow]: https://raw.githubusercontent.com/Ethan0007/ReSight.App/main/docs/images/test-result-flow.svg

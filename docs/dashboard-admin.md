# Dashboard access

Set `login.Username` and `login.Password` inside the `view.UseCredentials` callback in `Program.cs`. The [README example](../README.md#3-enable-the-dashboard) reads both values from the web app’s environment. Open the app’s HTTPS address followed by `/ReSight.html`. The existing `view.UseEnvironmentCredentials()` shortcut reads the same two variables.

- **Missing a value?** The dashboard stays locked. Set both variables and restart the app. Telemetry collection continues.
- **Changing the password?** Update the environment secret and restart each instance. Changing either credential invalidates sessions issued with the old values.
- **Signing out?** Choose **Sign out** at the bottom of the sidebar. The dashboard session expires after eight hours.
- **Running multiple instances?** Use the same credentials, ASP.NET Core Data Protection key ring and application name on each instance so all instances can read the dashboard cookie. Behind a proxy, configure trusted forwarded headers so the app recognizes HTTPS.
- **Using an existing sign-in policy?** You can keep `app.UseReSightView(view => view.AuthorizationPolicy = "YourAdminPolicy");` with your host’s authentication and authorization. In this mode, `view.SignOut` can call your host’s sign-out handler.

To collect telemetry without exposing a dashboard, register `AddReSight()` and omit `UseReSightView()`.

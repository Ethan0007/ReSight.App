# Create a dashboard admin from the command line

Use this recipe if your existing web app uses ASP.NET Core Identity and you want to provision an admin from a trusted console. It uses your app’s Identity database and password policy. The example uses an email address as the username. If your app already has an admin screen or uses SSO, follow the [admin login steps](../README.md#set-up-the-admin-username-and-password).

## Add the one-time setup command to your app

Your app needs its existing Identity user and role stores configured. This example uses `IdentityUser` and `IdentityRole`. Substitute your own types if they differ. If you use `AddDefaultIdentity`, enable roles with `.AddRoles<IdentityRole>()` on the Identity builder.

Set `const string role` below to the role your dashboard policy checks in `RequireRole(...)`. Both examples use `TelemetryAdmin`. The command creates the role in your app’s Identity store if needed and assigns the user to it. At the sign-in screen, the user enters their email and password. [Dashboard access policy](../README.md#set-up-dashboard-access)

Add `using Microsoft.AspNetCore.Identity;` at the top of `Program.cs`. Place the block below immediately after your existing `var app = builder.Build();`. Only the explicit setup command enters this block. It exits before the web server starts.

~~~csharp
if (args.Contains("--setup-resight-admin"))
{
    const string role = "TelemetryAdmin";
    var email = Environment.GetEnvironmentVariable("RESIGHT_SETUP_ADMIN_EMAIL");
    var password = Environment.GetEnvironmentVariable("RESIGHT_SETUP_ADMIN_PASSWORD");
    if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
        throw new InvalidOperationException("Supply the admin email and password for this setup run.");

    using var scope = app.Services.CreateScope();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
    var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

    var user = await users.FindByNameAsync(email);
    if (user is null)
    {
        user = new IdentityUser { UserName = email, Email = email };
        Check(await users.CreateAsync(user, password));
    }
    else if (!await users.CheckPasswordAsync(user, password))
    {
        throw new InvalidOperationException("The existing account's password did not match.");
    }

    if (!await roles.RoleExistsAsync(role))
        Check(await roles.CreateAsync(new IdentityRole(role)));
    if (!await users.IsInRoleAsync(user, role))
        Check(await users.AddToRoleAsync(user, role));

    Console.WriteLine("Dashboard admin access configured.");
    return;

    static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(", ", result.Errors.Select(e => e.Code)));
    }
}
~~~

## Enter the admin username and password

From your web project’s directory, use PowerShell 7.2 or later. Select the environment and Identity database for the app you want to administer. Enter the admin’s email and a password that meets your app’s policy at the masked prompts. The setup code above reads these variables for this command.

~~~powershell
try {
    $env:RESIGHT_SETUP_ADMIN_EMAIL = Read-Host 'Admin username (email address)' -MaskInput
    $env:RESIGHT_SETUP_ADMIN_PASSWORD = Read-Host 'Admin password' -MaskInput
    dotnet run -- --setup-resight-admin
} finally {
    Remove-Item Env:RESIGHT_SETUP_ADMIN_EMAIL, Env:RESIGHT_SETUP_ADMIN_PASSWORD -ErrorAction SilentlyContinue
}
~~~

After the command succeeds, start your app normally. Complete any email confirmation or MFA that your app requires, then sign in with the admin account. Open `/ReSight.html` on the app’s HTTPS address using the host and port shown at startup. [Open the dashboard portal](../README.md#open-the-dashboard-portal)

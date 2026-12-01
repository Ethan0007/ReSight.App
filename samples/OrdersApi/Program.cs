using ReSight.AspNetCore;
using Microsoft.AspNetCore.Identity;
using OrdersApi;

var builder = OrdersHost.CreateBuilder(args);
if (args.Contains("--init-demo"))
{
    await using var setup = builder.Build();
    await OrdersHost.InitializeDemoAsync(setup);
    return;
}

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

var app = builder.Build();
if (LocalDemoAccount.IsEnabled(app))
{
    await LocalDemoAccount.PrepareAsync(app);
}
OrdersHost.ConfigurePipeline(app);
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
OrdersHost.MapEndpoints(app);
app.Run();

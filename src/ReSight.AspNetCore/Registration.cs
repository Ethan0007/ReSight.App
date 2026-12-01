using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ReSight.AspNetCore;

public static class ReSightRegistration
{
    public static IServiceCollection AddReSight(this IServiceCollection services, Action<ReSightOptions>? configure = null)
    {
        if (services.Any(d => d.ServiceType == typeof(SqlStore))) throw new InvalidOperationException("ReSight is already registered.");
        services.AddSingleton(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var env = sp.GetRequiredService<IHostEnvironment>();
            var options = new ReSightOptions();
            config.GetSection("ReSight").Bind(options);
            if (string.IsNullOrWhiteSpace(options.ApplicationName)) options.ApplicationName = env.ApplicationName;
            config.GetSection("ReSight:Email").Bind(options.Alerts.Email);
            configure?.Invoke(options);
            if (string.IsNullOrWhiteSpace(options.ServiceName)) options.ServiceName = options.ApplicationName;
            if (options.Tests.BuildId is { Length: > 0 } id && !ReSight.Testing.TestReport.Identifier(id, 128))
                throw new InvalidOperationException("ReSight:Tests:BuildId must be an identifier of at most 128 characters.");
            foreach (var (suite, kind) in options.Tests.Suites)
                if (!ReSight.Testing.TestReport.Identifier(suite, 128) ||
                    !(string.Equals(kind, "Unit", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(kind, "Integration", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("ReSight:Tests:Suites requires a suite name and the type Unit or Integration.");
            if (options.RetentionDays < 1 || options.RetentionDays > 3650) throw new InvalidOperationException("RetentionDays must be between 1 and 3650.");
            return options;
        });
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<ReSightOptions>();
            using var scope = sp.CreateScope();
            var scoped = scope.ServiceProvider;
            var connection = options.Storage.Resolve?.Invoke(scoped);
            if (connection is null)
            {
                var named = sp.GetRequiredService<IConfiguration>().GetConnectionString("ReSight");
                if (named is not null)
                    connection = new(options.Storage.Provider, named);
                else
                {
                    var contexts = scoped.GetServices<DbContextOptions>().Select(o => o.ContextType).Distinct().ToArray();
                    if (contexts.Length != 1)
                        throw new InvalidOperationException("Select a DbContext with UseDbContext<T>() or set ConnectionStrings:ReSight.");
                    connection = ReSightStorageOptions.FromContext((DbContext)scoped.GetRequiredService(contexts[0]));
                }
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(connection.ConnectionString);
            return new SqlStore(connection, options, sp.GetRequiredService<IHostEnvironment>().EnvironmentName);
        });
        services.AddSingleton<CaptureBuffer>();
        services.AddSingleton<RequestCapture>();
        services.AddSingleton<EmailSettings>();
        services.AddSingleton<DependencyCapture>();
        services.AddSingleton<IStartupFilter, CaptureStartup>();
        services.AddSingleton<IDeveloperPageExceptionFilter, RequestExceptions>();
        services.Configure<MvcOptions>(mvc => mvc.Filters.Add(new RequestExceptions()));
        services.AddSingleton<ILoggerProvider, CaptureLoggerProvider>();
        services.AddLogging(logging => logging.AddFilter<CaptureLoggerProvider>(null, LogLevel.Trace));
        services.TryAddScoped<IReSightEmailSender>(sp =>
        {
            var options = sp.GetRequiredService<ReSightOptions>();
            return options.Alerts.SenderType is { } type
                ? (IReSightEmailSender)ActivatorUtilities.GetServiceOrCreateInstance(sp, type)
                : new SmtpSender(sp.GetRequiredService<EmailSettings>());
        });
        services.AddAntiforgery();
        services.AddHostedService<StorageWorker>();
        services.AddHostedService<DeliveryWorker>();
        return services;
    }
}
internal sealed class CaptureStartup : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, invoke) => context.RequestServices.GetRequiredService<RequestCapture>().Invoke(context, invoke));
        next(app);
    };
}

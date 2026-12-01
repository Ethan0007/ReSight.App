using System.Net.Mail;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ReSight.AspNetCore;

public enum ReSightDatabaseProvider { SqlServer, PostgreSql }

internal sealed record StorageConnection(ReSightDatabaseProvider Provider, string ConnectionString);

public sealed class ReSightOptions
{
    public string ApplicationName { get; set; } = "";
    public string ServiceName { get; set; } = "";
    public int RetentionDays { get; set; } = 30;
    public LogLevel MinimumLogLevel { get; set; } = LogLevel.Warning;
    public ReSightStorageOptions Storage { get; } = new();
    public ReSightAlertOptions Alerts { get; } = new();
    public ReSightTestOptions Tests { get; } = new();
    public IDictionary<string, string> DependencyNames { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class ReSightTestOptions
{
    public string? BuildId { get; set; }
    public string? PublishToken { get; set; }
    public Dictionary<string, string> Suites { get; } = new(StringComparer.Ordinal);
}

public sealed class ReSightStorageOptions
{
    public ReSightDatabaseProvider Provider { get; set; } = ReSightDatabaseProvider.SqlServer;
    internal Func<IServiceProvider, StorageConnection>? Resolve { get; private set; }

    public void UseConnectionString(ReSightDatabaseProvider provider, string connectionString)
    {
        if (!Enum.IsDefined(provider)) throw new ArgumentOutOfRangeException(nameof(provider));
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        Resolve = _ => new(provider, connectionString);
    }

    public void UseDbContext<T>() where T : DbContext =>
        Resolve = services => FromContext(services.GetRequiredService<T>());

    internal static StorageConnection FromContext(DbContext db)
    {
        var provider = db.Database.ProviderName switch
        {
            "Microsoft.EntityFrameworkCore.SqlServer" => ReSightDatabaseProvider.SqlServer,
            "Npgsql.EntityFrameworkCore.PostgreSQL" => ReSightDatabaseProvider.PostgreSql,
            _ => throw new InvalidOperationException("Select a SQL Server or PostgreSQL DbContext for ReSight.")
        };
        return new(provider, db.Database.GetConnectionString() ?? db.Database.GetDbConnection().ConnectionString);
    }
}

public sealed class ReSightAlertOptions
{
    public ReSightEmailOptions Email { get; } = new();
    internal Type? SenderType { get; private set; }
    public void UseSmtp(Action<ReSightEmailOptions> configure) => configure(Email);
    public void UseEmailSender<T>() where T : class, IReSightEmailSender => SenderType = typeof(T);
}

public sealed class ReSightEmailOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    public string From { get; set; } = "";
    public bool RequireAuthentication { get; set; }
    internal string? Username { get; private set; } = Environment.GetEnvironmentVariable("ReSight__Email__Username");
    internal string? Password { get; private set; } = Environment.GetEnvironmentVariable("ReSight__Email__Password");

    /// <summary>Supplies server-side credentials for authenticated SMTP delivery.</summary>
    public void UseCredentials(string? username, string? password)
    {
        RequireAuthentication = true;
        Username = username;
        Password = password;
    }
}

public sealed record ReSightEmail(string To, string Subject, string Body);
public interface IReSightEmailSender
{
    Task SendAsync(ReSightEmail email, CancellationToken cancellationToken);
}

internal sealed class SmtpSender(EmailSettings profiles) : IReSightEmailSender
{
    public async Task SendAsync(ReSightEmail email, CancellationToken cancellationToken)
    {
        var (settings, credentials) = await profiles.ForDelivery(cancellationToken);
        using var client = new SmtpClient(settings.Host, settings.Port)
            { EnableSsl = settings.UseStartTls, UseDefaultCredentials = false, Credentials = credentials };
        using var message = new MailMessage(settings.From, email.To, email.Subject, email.Body);
        await client.SendMailAsync(message, cancellationToken);
    }
}

public sealed class ReSightViewOptions
{
    public string Path { get; set; } = "/ReSight.html";
    public string AuthorizationPolicy { get; set; } = "ReSightAdmin";
    internal Action<ReSightDashboardCredentials>? ConfigureCredentials { get; private set; }

    /// <summary>Configures the built-in dashboard login at startup. Both credentials are required for sign-in.</summary>
    public void UseCredentials(Action<ReSightDashboardCredentials> configure) =>
        ConfigureCredentials = configure ?? throw new ArgumentNullException(nameof(configure));

    /// <summary>Protects the dashboard with the ReSight__Dashboard__Username and ReSight__Dashboard__Password environment variables.</summary>
    public void UseEnvironmentCredentials() => UseCredentials(login =>
    {
        login.Username = Environment.GetEnvironmentVariable("ReSight__Dashboard__Username");
        login.Password = Environment.GetEnvironmentVariable("ReSight__Dashboard__Password");
    });

    /// <summary>Ends the host's session and returns the response to a dashboard sign-out.</summary>
    public Func<HttpContext, Task<IResult>>? SignOut { get; set; }
}

public sealed class ReSightDashboardCredentials
{
    public string? Username { get; set; }
    public string? Password { get; set; }
}

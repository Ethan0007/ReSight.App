using System.Net;
using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReSight.AspNetCore;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record EmailSettingsInput(string Host, int Port, bool UseStartTls, string From, int Revision);
internal sealed record StoredEmailProfile(string Host, int Port, bool UseStartTls, string From, bool RequiresAuthentication = false);

internal sealed class EmailSettings(SqlStore store, ReSightOptions options)
{
    private readonly ReSightEmailOptions defaults = options.Alerts.Email;
    private readonly string? username = options.Alerts.Email.Username;
    private readonly string? password = options.Alerts.Email.Password;

    private async Task<(StoredEmailProfile Profile, int Revision)> Read(CancellationToken ct)
    {
        var rows = await store.Read("SELECT Document,Revision FROM ds.Metadata WHERE Scope=@scope AND Kind='email' AND ItemKey='smtp'", ct);
        var saved = rows.Count == 0 ? null : JsonSerializer.Deserialize<StoredEmailProfile>((string)rows[0]["document"]!, Data.Json);
        var authenticated = defaults.RequireAuthentication || saved?.RequiresAuthentication == true ||
            !string.IsNullOrEmpty(username) || !string.IsNullOrEmpty(password);
        var profile = !authenticated && saved is not null ? saved :
            new StoredEmailProfile(defaults.Host, defaults.Port, defaults.UseStartTls, saved?.From ?? defaults.From, authenticated);
        return (profile, rows.Count == 0 ? 0 : (int)rows[0]["revision"]!);
    }

    private string? DeliveryProblem(StoredEmailProfile profile)
    {
        if (profile.RequiresAuthentication && (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)))
            return "Email delivery is unavailable. Ask your administrator to configure the email credentials on the server and restart the application.";
        if (profile.RequiresAuthentication && !profile.UseStartTls)
            return "Enable STARTTLS in the server configuration for authenticated SMTP.";
        if (string.IsNullOrWhiteSpace(profile.Host) || profile.Port is < 1 or > 65535)
            return "Configure the SMTP host and port.";
        if (!MailAddress.TryCreate(profile.From, out var from) || from.Address != profile.From)
            return "Configure a valid sender address.";
        return null;
    }

    internal async Task<object> View(CancellationToken ct)
    {
        var (profile, revision) = await Read(ct);
        return new { profile.Host, profile.Port, profile.UseStartTls, profile.From, revision,
            serverManagedTransport = profile.RequiresAuthentication,
            problem = options.Alerts.SenderType is null ? DeliveryProblem(profile) : null,
            customSender = options.Alerts.SenderType?.Name };
    }

    internal async Task<string?> TestProblem(CancellationToken ct) =>
        options.Alerts.SenderType is null ? DeliveryProblem((await Read(ct)).Profile) : null;

    internal async Task<(StoredEmailProfile Profile, NetworkCredential? Credentials)> ForDelivery(CancellationToken ct)
    {
        var (profile, _) = await Read(ct);
        if (DeliveryProblem(profile) is { } problem) throw new InvalidOperationException(problem);
        return (profile, profile.RequiresAuthentication ? new NetworkCredential(username, password) : null);
    }

    internal async Task<(int Status, string Message)> Save(EmailSettingsInput input, CancellationToken ct)
    {
        if (options.Alerts.SenderType is not null) return (409, "The application configured a custom email sender.");
        var (effective, revision) = await Read(ct);
        if (input.Revision != revision) return (409, "The SMTP settings changed. Refresh before saving.");
        if (effective.RequiresAuthentication && (!string.Equals(effective.Host, input.Host, StringComparison.OrdinalIgnoreCase) ||
            effective.Port != input.Port || effective.UseStartTls != input.UseStartTls))
            return (400, "The application manages the authenticated SMTP connection.");
        if (string.IsNullOrWhiteSpace(input.Host) || input.Host.Length > 253 || Uri.CheckHostName(input.Host) == UriHostNameType.Unknown ||
            input.Port is < 1 or > 65535 || !MailAddress.TryCreate(input.From, out var from) || from.Address != input.From)
            return (400, "Enter an SMTP hostname, port and sender address.");
        var doc = JsonSerializer.Serialize(new StoredEmailProfile(input.Host, input.Port, input.UseStartTls, input.From, effective.RequiresAuthentication), Data.Json);
        var changed = await store.Execute(store.IsPostgres ? (revision == 0 ? """
            INSERT INTO ds.Metadata(Scope,Kind,ItemKey,Document) VALUES(@scope,'email','smtp',@doc)
            ON CONFLICT(Scope,Kind,ItemKey) DO NOTHING
            """ : """
            UPDATE ds.Metadata SET Document=@doc,Revision=Revision+1
            WHERE Scope=@scope AND Kind='email' AND ItemKey='smtp' AND Revision=@rev
            """) : """
            SET XACT_ABORT ON; BEGIN TRANSACTION;
            IF @rev=0
              INSERT ds.Metadata(Scope,Kind,ItemKey,Document)
                SELECT @scope,'email','smtp',@doc WHERE NOT EXISTS(
                  SELECT 1 FROM ds.Metadata WITH (UPDLOCK,HOLDLOCK) WHERE Scope=@scope AND Kind='email' AND ItemKey='smtp');
            ELSE
              UPDATE ds.Metadata SET Document=@doc,Revision=Revision+1 WHERE Scope=@scope AND Kind='email' AND ItemKey='smtp' AND Revision=@rev;
            COMMIT;
            """, ct, ("@rev", revision), ("@doc", doc));
        return changed == 1 ? (200, "Email settings saved.") : (409, "The SMTP settings changed. Refresh before saving.");
    }
}

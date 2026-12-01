using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using ReSight.Testing;

const string usage = """
    dotnet ReSight.TestReporter.dll --url <HTTPS dashboard URL> --build <artifact ID> --kind <unit|integration>
        --suite <name> --run <CI run ID> --environment <execution environment> --trx <file>
        [--trx <additional file>] [--attempt <positive number>] [--report-url <HTTPS CI link>]
    Set RESIGHT_PUBLISH_TOKEN in the publisher environment.
    """;
if (args.Length == 0 || args.Contains("--help"))
{
    Console.WriteLine(usage);
    return args.Length == 0 ? 1 : 0;
}
try
{
    var values = new Dictionary<string, string>();
    var files = new List<string>();
    for (int i = 0; i < args.Length; i += 2)
    {
        var flag = args[i];
        if (i + 1 == args.Length || args[i + 1].StartsWith("--"))
            throw new ArgumentException($"Missing value for {flag}.");
        if (flag == "--trx") files.Add(Path.GetFullPath(args[i + 1]));
        else if (flag is not ("--url" or "--build" or "--kind" or "--suite" or "--run" or "--attempt" or "--environment" or "--report-url")
            || !values.TryAdd(flag, args[i + 1])) throw new ArgumentException($"Unknown or repeated option {flag}.");
    }
    string Required(string flag) => values.TryGetValue(flag, out var value) ? value : throw new ArgumentException($"Supply {flag}.");
    if (!Uri.TryCreate(Required("--url"), UriKind.Absolute, out var url) || url.Scheme != "https" ||
        url.UserInfo.Length + url.Query.Length + url.Fragment.Length != 0) throw new ArgumentException("Supply an HTTPS dashboard URL.");
    var kind = Required("--kind").ToLowerInvariant() switch
    {
        "unit" => "Unit", "integration" => "Integration", _ => throw new ArgumentException("Use --kind unit or integration.")
    };
    if (files.Count == 0) throw new ArgumentException("Supply at least one --trx file.");
    if (!int.TryParse(values.GetValueOrDefault("--attempt", "1"), out var attempt) || attempt < 1)
        throw new ArgumentException("Supply a positive attempt number.");
    var token = Environment.GetEnvironmentVariable("RESIGHT_PUBLISH_TOKEN");
    if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("Set RESIGHT_PUBLISH_TOKEN.");
    var reports = files.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        .Select(Trx.Read).ToList();
    if (reports.GroupBy(r => r.Id).Any(g => g.Count() > 1)) throw new InvalidDataException("The same TRX run was supplied more than once.");
    var report = new TestReport(Required("--build"), kind, Required("--suite"), Required("--run"), attempt,
        Required("--environment"), reports.Max(r => r.End), (long)(reports.Max(r => r.End) - reports.Min(r => r.Start)).TotalMilliseconds,
        reports.Sum(r => r.Total), reports.Sum(r => r.Passed), reports.Sum(r => r.Failed), reports.Sum(r => r.Skipped),
        reports.Any(r => r.RunFailed), reports.Any(r => r.Incomplete),
        reports.SelectMany(r => r.FailedMethods).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(50).ToArray(),
        values.GetValueOrDefault("--report-url"));
    if (!report.Valid()) throw new InvalidDataException("Report metadata or counts are invalid.");
    using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
    var caPath = Environment.GetEnvironmentVariable("RESIGHT_CA_CERTIFICATE");
    using var ca = string.IsNullOrWhiteSpace(caPath) ? null : X509CertificateLoader.LoadCertificateFromFile(caPath);
    if (ca is not null)
        handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { ca }
        };
    using var http = new HttpClient(handler);
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    using var response = await http.PostAsJsonAsync(url.AbsoluteUri.TrimEnd('/') + "/api/test-reports", report);
    if (!response.IsSuccessStatusCode)
    {
        Console.Error.WriteLine($"Publish failed (HTTP {(int)response.StatusCode}).");
        return 1;
    }
    Console.WriteLine($"Published {kind} suite {report.Suite} for {report.BuildId}: {report.Status} ({report.Total} tests).");
    return 0;
}
catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or FormatException
    or OverflowException or InvalidDataException or System.Xml.XmlException or HttpRequestException or TaskCanceledException
    or System.Security.Cryptography.CryptographicException)
{
    Console.Error.WriteLine(ex is System.Xml.XmlException ? "Invalid TRX XML." : ex.Message);
    return 1;
}

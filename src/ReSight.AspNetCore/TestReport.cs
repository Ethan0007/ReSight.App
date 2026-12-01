namespace ReSight.Testing;

internal sealed record TestReport(string BuildId, string Kind, string Suite, string Run, int Attempt,
    string Environment, DateTimeOffset FinishedAt, long DurationMs, int Total, int Passed, int Failed,
    int Skipped, bool RunFailed, bool Incomplete, string[] FailedMethods, string? ReportUrl)
{
    public string Status => Failed > 0 || RunFailed ? "Failed" :
        Incomplete || (long)Passed + Skipped < Total ? "Incomplete" :
        Total == 0 ? "No tests ran" : Passed == 0 ? "Skipped" : "Passed";

    internal static bool Identifier(string? s, int limit) => s is { Length: > 0 } &&
        s.Length <= limit && s == s.Trim() && !s.Any(char.IsControl);

    internal bool Valid() => Identifier(BuildId, 128) && Kind is "Unit" or "Integration" &&
        Identifier(Suite, 128) && Identifier(Run, 160) && Identifier(Environment, 128) && Attempt > 0 &&
        FinishedAt != default && DurationMs >= 0 && Total >= 0 && Passed >= 0 && Failed >= 0 && Skipped >= 0 &&
        (long)Passed + Failed + Skipped <= Total && FailedMethods is { Length: <= 50 } &&
        FailedMethods.All(n => Identifier(n, 256)) &&
        (ReportUrl is null || (Identifier(ReportUrl, 2048) && Uri.TryCreate(ReportUrl, UriKind.Absolute, out var link)
            && link.Scheme == Uri.UriSchemeHttps && link.UserInfo.Length == 0));
}

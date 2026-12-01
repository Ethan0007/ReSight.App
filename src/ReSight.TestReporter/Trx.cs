using System.Globalization;
using System.Xml;
using System.Xml.Linq;

internal sealed record Trx(Guid Id, DateTimeOffset Start, DateTimeOffset End, int Total, int Passed, int Failed,
    int Skipped, bool RunFailed, bool Incomplete, string[] FailedMethods)
{
    internal static Trx Read(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = 64 * 1024 * 1024 });
        var root = XDocument.Load(reader).Root;
        if (root?.Name.LocalName != "TestRun" || !Guid.TryParse((string?)root.Attribute("id"), out var id))
            throw new InvalidDataException("Expected a TRX TestRun with a run ID.");
        var ns = root.Name.Namespace;
        var summary = root.Element(ns + "ResultSummary");
        var counters = summary?.Element(ns + "Counters") ?? throw new InvalidDataException("Missing TRX counters.");
        int Count(string key, bool required = false)
        {
            var value = (string?)counters.Attribute(key);
            if (value is null && !required) return 0;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                throw new InvalidDataException($"Invalid TRX counter {key}.");
            return count;
        }
        DateTimeOffset Time(string key)
        {
            if (!DateTimeOffset.TryParse((string?)root.Element(ns + "Times")?.Attribute(key), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var result))
                throw new InvalidDataException($"Invalid TRX {key} time.");
            return result;
        }
        var start = Time("start");
        var end = Time("finish");
        if (end < start) throw new InvalidDataException("TRX finish precedes start.");
        var results = root.Element(ns + "Results")?.Descendants(ns + "UnitTestResult")
            .Where(r => r.Element(ns + "InnerResults") is null).ToArray() ?? [];
        var failedIds = results.Where(r => (string?)r.Attribute("outcome") is "Failed" or "Error" or "Timeout")
            .Select(r => (string?)r.Attribute("testId")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var methods = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var test in root.Element(ns + "TestDefinitions")?.Elements(ns + "UnitTest") ?? [])
        {
            if (!failedIds.Contains((string?)test.Attribute("id") ?? "")) continue;
            var method = test.Element(ns + "TestMethod");
            var type = ((string?)method?.Attribute("className"))?.Split(',')[0];
            var name = (string?)method?.Attribute("name");
            // Use simple method identifiers only. Adapter display names can contain test arguments.
            if (!SafeIdentifier(type) || !SafeIdentifier(name)) continue;
            var full = type + "." + name;
            if (full.Length <= 256) methods.Add(full);
        }
        var total = Count("total", true);
        var passed = Count("passed", true);
        var failed = checked(Count("failed") + Count("error") + Count("timeout"));
        var skipped = Math.Max(Count("notExecuted"), results.Count(r => (string?)r.Attribute("outcome") == "NotExecuted"));
        var outcome = (string?)summary!.Attribute("outcome");
        var runFailed = outcome is "Failed" or "Error" or "Timeout";
        var incomplete = outcome is not ("Completed" or "Passed" or "Failed" or "Error" or "Timeout" or "NotExecuted")
            || Count("aborted") != 0 || Count("inconclusive") != 0;
        return new(id, start, end, total, passed, failed, skipped, runFailed, incomplete, methods.Take(50).ToArray());
    }

    private static bool SafeIdentifier(string? text) => !string.IsNullOrEmpty(text) &&
        text.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '+' or '`');
}

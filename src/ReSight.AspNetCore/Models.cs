using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace ReSight.AspNetCore;

internal sealed record Observation(string Kind, string Service, string Peer, string Operation, string TraceId,
    string SpanId, string? ParentId, DateTime At, double DurationMs, int? Status, bool Failed,
    string? Level = null, string? Details = null, string? ExceptionType = null)
{
    public Guid EventKey { get; } = Guid.NewGuid();
}

internal sealed class CaptureBuffer
{
    internal Channel<Observation> Queue { get; } = Channel.CreateBounded<Observation>(
        new BoundedChannelOptions(4096) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private long dropped;
    public long Dropped => Interlocked.Read(ref dropped);
    public void Add(Observation item)
    {
        if (!Queue.Writer.TryWrite(item)) Interlocked.Increment(ref dropped);
    }
}

internal static class Data
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static string Limit(string? value, int n) => value is null ? "" : value.Length <= n ? value : value[..n];
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static Stream OpenResource(string filename) =>
        typeof(Data).Assembly.GetManifestResourceStream("ReSight.AspNetCore." + filename)
            ?? throw new InvalidOperationException("Missing embedded resource: " + filename);
    internal static string Resource(string filename)
    {
        using var stream = OpenResource(filename);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

internal sealed record AlertRule(string Name, string Route, string StatusGroup, int Threshold,
    int Minutes, int Cooldown, string Recipients, bool Enabled);
internal sealed record StoredRule(Guid Id, int Revision, AlertRule Rule);
internal sealed record TestEmail(string To);

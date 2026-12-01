using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient.Diagnostics;
using Microsoft.Extensions.Logging;

namespace ReSight.AspNetCore;

internal sealed class RequestSession(string trace, string span, string service, CaptureBuffer buffer)
{
    internal static readonly AsyncLocal<RequestSession?> Current = new();
    internal string Trace { get; } = trace;
    internal string Span { get; } = span;
    internal bool BelongsTo(CaptureBuffer owner) => ReferenceEquals(buffer, owner);
    internal string? Details { get; set; }
    internal string? ExceptionType { get; set; }
    internal bool Closed { get; set; }
    internal void Record(string kind, string peer, string operation, DateTime at, double duration, int? status, bool failed,
        string? span = null, string? parent = null, string? level = null)
    {
        if (Closed) return;
        buffer.Add(new(kind, service, Data.Limit(peer, 256), Data.Limit(operation, 512), Trace,
            span ?? ActivitySpanId.CreateRandom().ToHexString(), parent ?? Span, at, duration, status, failed, level));
    }
}

internal sealed class RequestCapture(ReSightOptions options, CaptureBuffer buffer, DependencyCapture dependencies)
{
    internal PathString? DashboardPath { get; set; }
    internal async Task Invoke(HttpContext context, RequestDelegate next)
    {
        if (DashboardPath is { } path && context.Request.Path.StartsWithSegments(path))
        {
            await next(context);
            return;
        }
        dependencies.Start();
        var activity = Activity.Current;
        var trace = activity?.TraceId.ToHexString() ?? ActivityTraceId.CreateRandom().ToHexString();
        var span = activity?.SpanId.ToHexString() ?? ActivitySpanId.CreateRandom().ToHexString();
        var session = new RequestSession(trace, span, options.ServiceName, buffer);
        var previous = RequestSession.Current.Value;
        RequestSession.Current.Value = session;
        var start = DateTime.UtcNow;
        var clock = Stopwatch.GetTimestamp();
        int? unhandledStatus = null;
        try { await next(context); }
        catch (Exception ex)
        {
            session.ExceptionType = RequestExceptions.TypeName(ex);
            unhandledStatus = ex switch
            {
                OperationCanceledException or IOException when context.RequestAborted.IsCancellationRequested => 499,
                BadHttpRequestException badRequest => badRequest.StatusCode,
                _ => StatusCodes.Status500InternalServerError
            };
            throw;
        }
        finally
        {
            session.Closed = true;
            RequestSession.Current.Value = previous;
            var handled = context.Features.Get<IExceptionHandlerFeature>();
            if (handled?.Error is { } error) session.ExceptionType ??= RequestExceptions.TypeName(error);
            var code = !context.Response.HasStarted && unhandledStatus is int status ? status : context.Response.StatusCode;
            var route = ((handled?.Endpoint ?? context.GetEndpoint()) as RouteEndpoint)?.RoutePattern.RawText;
            var operation = Data.Limit(context.Request.Method, 16) + " " + (route is null ? "(unmatched)" : "/" + route.TrimStart('/'));
            var caller = context.Request.Headers.ContainsKey("Sec-Fetch-Mode") ? "Web browser" :
                context.Request.Headers.ContainsKey("traceparent") ? "Upstream service" : "HTTP client";
            buffer.Add(new("Request", options.ServiceName, caller, Data.Limit(operation, 512), trace, span,
                activity?.ParentSpanId.ToHexString(), start, Stopwatch.GetElapsedTime(clock).TotalMilliseconds,
                code, code >= 400 || unhandledStatus.HasValue, Details: session.Details, ExceptionType: session.ExceptionType));
        }
    }
}

internal sealed class DependencyCapture(ReSightOptions options, CaptureBuffer buffer) : IDisposable, IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>
{
    private readonly object gate = new();
    private ActivityListener? http;
    private IDisposable? sources;
    private readonly List<IDisposable> subscriptions = [];
    private readonly ConcurrentDictionary<Guid, (RequestSession Session, long Start, string Database)> commands = new();

    internal void Start()
    {
        lock (gate)
        {
            if (http is not null) return;
            http = new ActivityListener
            {
                ShouldListenTo = s => s.Name is "System.Net.Http" or "Npgsql",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => RequestSession.Current.Value is { Closed: false } session && session.BelongsTo(buffer)
                    ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
                ActivityStopped = a =>
                {
                    if (RequestSession.Current.Value is not { Closed: false } s || !s.BelongsTo(buffer)) return;
                    if (a.Source.Name == "Npgsql")
                    {
                        // Command activities have a query tag. Persist only the database name and timings.
                        if (a.GetTagItem("db.query.text") is not null)
                            s.Record("PostgreSQL", a.GetTagItem("db.namespace")?.ToString() ?? "PostgreSQL", "SQL command",
                                a.StartTimeUtc, a.Duration.TotalMilliseconds, null, a.Status == ActivityStatusCode.Error,
                                a.SpanId.ToHexString(), a.ParentSpanId.ToHexString());
                        return;
                    }
                    var host = a.GetTagItem("server.address")?.ToString() ?? "HTTP dependency";
                    var peer = options.DependencyNames.TryGetValue(host, out var name) ? name : host;
                    var code = int.TryParse(a.GetTagItem("http.response.status_code")?.ToString(), out var parsed) ? parsed : (int?)null;
                    s.Record("HTTP", peer, a.GetTagItem("http.request.method")?.ToString() ?? "HTTP",
                        a.StartTimeUtc, a.Duration.TotalMilliseconds, code, code >= 400 || a.Status == ActivityStatusCode.Error,
                        a.SpanId.ToHexString(), a.ParentSpanId.ToHexString());
                }
            };
            ActivitySource.AddActivityListener(http);
            sources = DiagnosticListener.AllListeners.Subscribe(this);
        }
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "SqlClientDiagnosticListener")
            lock (gate) subscriptions.Add(listener.Subscribe(this, name => name == SqlClientCommandBefore.Name ||
                name == SqlClientCommandAfter.Name || name == SqlClientCommandError.Name));
    }

    public void OnNext(KeyValuePair<string, object?> notification)
    {
        if (notification.Value is SqlClientCommandBefore before && RequestSession.Current.Value is { Closed: false } s && s.BelongsTo(buffer))
            commands[before.OperationId] = (s, Stopwatch.GetTimestamp(), before.Command.Connection?.Database ?? "SQL Server");
        else if (notification.Value is SqlClientCommandAfter after) Finish(after.OperationId, false);
        else if (notification.Value is SqlClientCommandError error) Finish(error.OperationId, true);
    }

    private void Finish(Guid id, bool failed)
    {
        if (!commands.TryRemove(id, out var cmd)) return;
        var elapsed = Stopwatch.GetElapsedTime(cmd.Start);
        cmd.Session.Record("SQL", cmd.Database, "SQL command", DateTime.UtcNow - elapsed, elapsed.TotalMilliseconds, null, failed);
    }
    public void OnCompleted() { }
    public void OnError(Exception error) { }
    public void Dispose()
    {
        lock (gate) { http?.Dispose(); sources?.Dispose(); foreach (var sub in subscriptions) sub.Dispose(); }
        commands.Clear();
    }
}

internal sealed class CaptureLoggerProvider(ReSightOptions options) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, options);
    public void Dispose() { }
    private sealed class Logger(string category, ReSightOptions options) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= options.MinimumLogLevel && RequestSession.Current.Value is { Closed: false };
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            // Raw messages, arguments and exception messages may contain credentials.
            var label = category + " #" + id.Id + (exception is null ? "" : " · " + exception.GetType().Name);
            RequestSession.Current.Value?.Record("Log", "", label, DateTime.UtcNow, 0, null, level >= LogLevel.Error, level: level.ToString());
        }
    }
}

public static class ReSightRequestDetails
{
    private static readonly Regex Sensitive = new("pass|secret|token|auth|cookie|card|pan$|cvv|cvc|ssn|social|account|iban|email|phone|key|credential", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static RouteHandlerBuilder WithReSightRequestFields(this RouteHandlerBuilder builder, params string[] fields)
    {
        if (fields.Length > 12 || fields.Any(f => string.IsNullOrEmpty(f) || !Regex.IsMatch(f, "^[A-Za-z][A-Za-z0-9_]{0,47}$") || Sensitive.IsMatch(f)))
            throw new ArgumentException("Choose up to twelve non-sensitive scalar field names.", nameof(fields));
        // Inspect bound JSON body properties only. Never read or buffer an incoming stream.
        builder.AddEndpointFilterFactory((factory, next) =>
        {
            var bindings = factory.MethodInfo.GetParameters().SelectMany((p, i) =>
                (p.ParameterType.IsClass && p.GetCustomAttributes().Any(a => a is Microsoft.AspNetCore.Mvc.FromBodyAttribute)
                ? p.ParameterType.GetProperties(BindingFlags.Instance | BindingFlags.Public) : Array.Empty<PropertyInfo>())
                .Where(prop => prop.GetIndexParameters().Length == 0 && fields.Contains(prop.Name, StringComparer.OrdinalIgnoreCase))
                .Select(prop => (Index: i, Property: prop))).ToArray();
            return async invocation =>
            {
                if (RequestSession.Current.Value is { } session)
                {
                    var values = new Dictionary<string, string>();
                    foreach (var binding in bindings)
                    {
                        if (invocation.Arguments[binding.Index] is not { } body) continue;
                        var raw = binding.Property.GetValue(body);
                        if (raw is not (string or int or long or bool or decimal or double or float or short)) continue;
                        var value = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                        values[binding.Property.Name] = Regex.IsMatch(value, @"\A[A-Za-z0-9 ._-]{1,64}\z") &&
                            !Regex.IsMatch(value, @"(?:\d[ -]?){12,}") ? value : "[redacted]";
                    }
                    if (values.Count != 0) session.Details = JsonSerializer.Serialize(values);
                }
                return await next(invocation);
            };
        });
        return builder;
    }
}

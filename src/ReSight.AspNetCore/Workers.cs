using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ReSight.AspNetCore;

internal sealed class StorageWorker(SqlStore store, CaptureBuffer buffer, ReSightOptions options, EndpointDataSource endpoints,
    IHostApplicationLifetime lifetime, ILogger<StorageWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(stopping);
        var nextMaintenance = DateTime.MinValue;
        var pending = new List<Observation>(128);
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                if (!store.Ready.IsCompletedSuccessfully) await store.Initialize(stopping);
                if (DateTime.UtcNow >= nextMaintenance)
                {
                    var routes = endpoints.Endpoints.OfType<RouteEndpoint>().Where(e => e.Metadata.GetMetadata<DashboardEndpoint>() is null)
                        .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? new[] { "ANY" })
                        .Select(m => m + " /" + e.RoutePattern.RawText?.TrimStart('/'))).Distinct().Order().ToArray();
                    await store.SaveCatalog(options.ServiceName, routes, stopping);
                    await store.Purge(options.RetentionDays, stopping);
                    nextMaintenance = DateTime.UtcNow.AddMinutes(5);
                }
                while (pending.Count < 128 && buffer.Queue.Reader.TryRead(out var item)) pending.Add(item);
                if (pending.Count > 0)
                {
                    await store.Batch(pending, stopping);
                    pending.Clear();
                    continue;
                }
                if (buffer.Queue.Reader.Completion.IsCompleted) return;
                await Task.Delay(250, stopping);
            }
            catch (Exception ex) when (!stopping.IsCancellationRequested)
            {
                log.LogWarning("ReSight storage is unavailable ({ErrorType}). Retrying in five seconds.", ex.GetType().Name);
                await Task.Delay(5000, stopping);
            }
        }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        buffer.Queue.Writer.TryComplete();
        if (ExecuteTask is { } work && store.Ready.IsCompletedSuccessfully)
            await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(4), ct));
        await base.StopAsync(ct);
    }
}

internal sealed class DeliveryWorker(SqlStore store, IServiceScopeFactory scopes, ILogger<DeliveryWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await store.Ready.WaitAsync(ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var lease = Guid.NewGuid();
                var jobs = await store.Read(store.IsPostgres ? """
                    WITH job AS (SELECT Id FROM ds.EmailOutbox WHERE Scope=@scope AND State IN ('Pending','Sending')
                        AND Due<=now() ORDER BY Due,Id LIMIT 1 FOR UPDATE SKIP LOCKED)
                    UPDATE ds.EmailOutbox e SET State='Sending',Lease=@lease,Due=now()+interval '2 minutes',Attempts=e.Attempts+1
                    FROM job WHERE e.Id=job.Id RETURNING e.Id,e.Recipient,e.Subject,e.Body,e.Attempts
                    """ : """
                    ;WITH job AS (SELECT TOP (1) * FROM ds.EmailOutbox WITH (UPDLOCK,READPAST,READCOMMITTEDLOCK)
                        WHERE Scope=@scope AND State IN ('Pending','Sending') AND Due<=SYSUTCDATETIME() ORDER BY Due,Id)
                    UPDATE job SET State='Sending',Lease=@lease,Due=DATEADD(minute,2,SYSUTCDATETIME()),Attempts=Attempts+1
                        OUTPUT inserted.Id, inserted.Recipient, inserted.Subject, inserted.Body,inserted.Attempts;
                    """, ct, ("@lease", lease));
                if (jobs.Count == 0) { await Task.Delay(1500, ct); continue; }
                var job = jobs[0];
                var attempts = (int)job["attempts"]!;
                var state = "Sent";
                string? error = null;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    await scope.ServiceProvider.GetRequiredService<IReSightEmailSender>().SendAsync(
                        new((string)job["recipient"]!, (string)job["subject"]!, (string)job["body"]!), timeout.Token);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    state = attempts >= 8 ? "Failed" : "Pending";
                    error = ex.GetType().Name;
                }
                var due = store.IsPostgres ? "now() + @delay * interval '1 second'" : "DATEADD(second,@delay,SYSUTCDATETIME())";
                await store.Execute($"""
                    UPDATE ds.EmailOutbox SET State=@state,LastError=@error,Lease=NULL,Due={due}
                    WHERE Scope=@scope AND Id=@id AND Lease=@lease
                    """, ct, ("@state", state), ("@error", error), ("@delay", Math.Min(3600, 15 * (1 << Math.Min(attempts, 8)))),
                    ("@id", job["id"]), ("@lease", lease));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("ReSight delivery worker will retry ({ErrorType}).", ex.GetType().Name);
                await Task.Delay(5000, ct);
            }
        }
    }
}

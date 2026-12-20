using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Records every exception thrown in the process (caught or not) to the <c>exceptions</c> table.
/// </summary>
/// <remarks>
/// Hooks <see cref="AppDomain.FirstChanceException"/>, so exceptions are captured at the throw site.
/// Writes happen on a background loop through a bounded queue; when the queue is full the oldest entries
/// are dropped so a flood can never block the application. Exceptions raised by the writer itself are
/// ignored to avoid feedback loops, and each exception object is recorded once even if it is rethrown.
/// </remarks>
public sealed class ExceptionCaptureService(
    IServiceScopeFactory scopeFactory,
    ILogger<ExceptionCaptureService> logger) : BackgroundService
{
    private static readonly Channel<ExceptionRecord> Queue = Channel.CreateBounded<ExceptionRecord>(
        new BoundedChannelOptions(5000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

    private static readonly ConditionalWeakTable<Exception, object> Seen = new();
    private static readonly AsyncLocal<bool> InWriter = new();
    [ThreadStatic] private static bool inHandler;

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
        TaskScheduler.UnobservedTaskException -= OnUnobserved;
        await base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        InWriter.Value = true; // flows to everything this loop awaits, so its own exceptions are ignored

        var batch = new List<ExceptionRecord>(100);
        try
        {
            while (await Queue.Reader.WaitToReadAsync(stoppingToken))
            {
                batch.Clear();
                while (batch.Count < 100 && Queue.Reader.TryRead(out var item))
                    batch.Add(item);

                await WriteAsync(batch);
            }
        }
        catch (OperationCanceledException)
        {
        }

        // Flush whatever is left on shutdown.
        batch.Clear();
        while (Queue.Reader.TryRead(out var rest))
            batch.Add(rest);
        if (batch.Count > 0)
            await WriteAsync(batch);
    }

    private async Task WriteAsync(List<ExceptionRecord> batch)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<GatewayDb>();
            db.Exceptions.AddRange(batch);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await db.SaveChangesAsync(cts.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not write {Count} exception(s) to the exceptions table", batch.Count);
        }
    }

    private static void OnFirstChance(object? sender, FirstChanceExceptionEventArgs e)
    {
        Enqueue(e.Exception, "FirstChance");
    }

    private static void OnUnhandled(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            Enqueue(ex, "Unhandled" + (e.IsTerminating ? " (terminating)" : string.Empty));
    }

    private static void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        foreach (var ex in e.Exception.InnerExceptions)
            Enqueue(ex, "UnobservedTask");
    }

    private static void Enqueue(Exception ex, string source)
    {
        if (inHandler || InWriter.Value)
            return;

        // Cancellation is routine (aborted requests, shutdown) and would flood the table.
        // TaskCanceledException derives from OperationCanceledException.
        if (ex is OperationCanceledException)
            return;

        inHandler = true;
        try
        {
            if (!Seen.TryAdd(ex, string.Empty) && source == "FirstChance")
                return; // rethrow of an exception already recorded

            var record = ExceptionRecord.From(ex, source, null);
            // At first chance the exception has no stack trace yet, so capture the current call stack.
            record.StackTrace = string.IsNullOrEmpty(ex.StackTrace)
                ? new StackTrace(2, true).ToString()
                : record.StackTrace;
            Queue.Writer.TryWrite(record);
        }
        catch
        {
            // Never let logging throw from inside the exception pipeline.
        }
        finally
        {
            inHandler = false;
        }
    }
}

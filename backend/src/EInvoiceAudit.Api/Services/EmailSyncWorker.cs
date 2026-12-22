using EInvoiceAudit.Application.Common.Interfaces;
using EInvoiceAudit.Application.Features.EmailSync;
using EInvoiceAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EInvoiceAudit.Api.Services;

public sealed class EmailSyncWorker : BackgroundService
{
    public static readonly TimeSpan SchedulePollInterval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly IEmailSyncQueue _queue;
    private readonly EmailSyncRunner _runner;
    private readonly EmailSyncRunStarter _starter;
    private readonly EmailSyncRunOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EmailSyncWorker> _logger;

    public EmailSyncWorker(
        IServiceScopeFactory scopes,
        IEmailSyncQueue queue,
        EmailSyncRunner runner,
        EmailSyncRunStarter starter,
        EmailSyncRunOptions options,
        TimeProvider timeProvider,
        ILogger<EmailSyncWorker> logger)
    {
        _scopes = scopes;
        _queue = queue;
        _runner = runner;
        _starter = starter;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await SafeAsync(RecoverAsync, stoppingToken);
        var nextSchedule = _timeProvider.GetUtcNow();

        while (!stoppingToken.IsCancellationRequested)
        {
            if (_options.SchedulerEnabled && _timeProvider.GetUtcNow() >= nextSchedule)
            {
                await SafeAsync(QueueDueRunsAsync, stoppingToken);
                nextSchedule = _timeProvider.GetUtcNow() + SchedulePollInterval;
            }

            while (_queue.TryDequeue(out var queued))
            {
                await SafeAsync(ct => _runner.RunAsync(queued, ct), stoppingToken);
            }

            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                wait.CancelAfter(SchedulePollInterval);
                var logId = await _queue.DequeueAsync(wait.Token);
                await SafeAsync(ct => _runner.RunAsync(logId, ct), stoppingToken);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RecoverAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var recovered = await _starter.RecoverInterruptedRunsAsync(db, cancellationToken);
        if (recovered > 0)
        {
            _logger.LogWarning("Marked {Count} email sync runs as interrupted after a restart.", recovered);
        }

        var queued = await db.EmailSyncLogs
            .AsNoTracking()
            .Where(l => l.Status == EmailSyncRunStatus.QUEUED)
            .OrderBy(l => l.StartedAt)
            .Select(l => l.Id)
            .ToListAsync(cancellationToken);
        foreach (var id in queued)
        {
            _queue.Enqueue(id);
        }
    }

    private async Task QueueDueRunsAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var now = _timeProvider.GetUtcNow();
        var configs = await db.EmailSyncConfigs
            .AsNoTracking()
            .Where(c => c.IsEnabled && c.PasswordCiphertext != null)
            .ToListAsync(cancellationToken);

        foreach (var config in configs)
        {
            var recent = await db.EmailSyncLogs
                .AsNoTracking()
                .Where(l => l.ConfigId == config.Id)
                .OrderByDescending(l => l.StartedAt)
                .Take(EmailSyncSchedule.MaxBackoffExponent + 1)
                .ToListAsync(cancellationToken);
            if (!EmailSyncSchedule.IsDue(config, recent, now))
            {
                continue;
            }

            var log = await _starter.TryQueueAsync(db, config, EmailSyncTrigger.SCHEDULED, cancellationToken);
            if (log is not null)
            {
                _queue.Enqueue(log.Id);
            }
        }
    }

    private async Task SafeAsync(Func<CancellationToken, Task> action, CancellationToken stoppingToken)
    {
        try
        {
            await action(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Email sync worker step failed; the worker keeps running.");
        }
    }
}

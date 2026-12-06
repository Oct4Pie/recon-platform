using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Recon.Core;

namespace Recon.Api;

public sealed class InboxWorker(ServiceBusClient bus, BlobServiceClient storage, IServiceScopeFactory scopes,
    ILogger<InboxWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var processor = bus.CreateProcessor(FileNotice.Queue, new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,
            MaxConcurrentCalls = 2,
            MaxAutoLockRenewalDuration = TimeSpan.FromMinutes(10)
        });
        processor.ProcessMessageAsync += ProcessAsync;
        processor.ProcessErrorAsync += args =>
        {
            log.LogError(args.Exception, "Service Bus error from {Source}", args.ErrorSource);
            return Task.CompletedTask;
        };
        await processor.StartProcessingAsync(stoppingToken);
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            await processor.StopProcessingAsync();
        }
    }

    private async Task ProcessAsync(ProcessMessageEventArgs args)
    {
        using var trace = log.BeginScope("Inbox delivery {MessageId}", args.Message.MessageId);
        var ct = args.CancellationToken;
        try
        {
            if (args.Message.Subject != "inbox.v1")
                throw new InputException("Unsupported file notice schema.");
            var notice = args.Message.Body.ToObjectFromJson<FileNotice>()
                ?? throw new InputException("Missing file notice.");
            notice.Route();
            if (notice.Hash is not { Length: 64 } || notice.Hash.Any(c => !char.IsAsciiHexDigitUpper(c)))
                throw new InputException("Expected upper-case SHA-256 digest.");
            var blob = storage.GetBlobContainerClient(FileNotice.Container).GetBlobClient(notice.BlobName);
            await using var stream = await blob.OpenReadAsync(cancellationToken: ct);
            var data = await FileNotice.ReadAsync(stream, ct);
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<Ingestion>().ProcessAsync(notice, data, ct);
            await args.CompleteMessageAsync(args.Message, ct);
            log.LogInformation("Inbox receipt {Receipt} has {Accepted} accepted and {Rejected} quarantined rows",
                result.Id, result.Accepted, result.Rejected);
            if (result.Rejected > 0)
                log.LogWarning("Ingestion quarantined rows for receipt {Receipt}", result.Id);
        }
        catch (Exception ex) when (ex is InputException or JsonException)
        {
            log.LogError(ex, "Failed ingestion: invalid notice");
            await args.DeadLetterMessageAsync(args.Message, "InvalidFile", ex.Message, ct);
        }
        // Azure Monitor matches this trace before the processor handles the retry.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Failed ingestion");
            throw;
        }
    }
}

public sealed class DailyWorker(IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock,
    ILogger<DailyWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var hour = config.GetValue("Schedule:UtcHour", 6);
        if (hour is < 0 or > 23)
            throw new InvalidOperationException("Schedule:UtcHour must be 0–23.");
        var rules = config.GetSection("Schedule:Rules").Get<MatchRules>() ?? new();
        rules.Validate();
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        DateOnly? completed = null;
        do
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var slot = DateOnly.FromDateTime(now);
            if (now.Hour < hour || completed == slot)
                continue;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var run = await scope.ServiceProvider.GetRequiredService<Reconciliation>()
                    .RunAsync(slot.AddDays(-1), rules, "scheduler", stoppingToken, slot);
                completed = slot;
                log.LogInformation("Daily reconciliation {Run} for {Date} has {Breaks} breaks",
                    run.Id, run.BusinessDate, run.Breaks);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Daily reconciliation failed for slot {Slot}", slot);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

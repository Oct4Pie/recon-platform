using Azure.Messaging.ServiceBus;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Recon.Core;

namespace Recon.Functions;

public sealed class InboxTrigger(ServiceBusClient bus, ILogger<InboxTrigger> log)
{
    [Function(nameof(InboxTrigger))]
    public async Task RunAsync([BlobTrigger("inbox/{name}")] Stream blob, string name, CancellationToken ct)
    {
        try
        {
            var notice = new FileNotice(name, "");
            notice.Route();
            var bytes = await FileNotice.ReadAsync(blob, ct);
            notice = notice with { Hash = FileNotice.Digest(bytes) };
            await using var sender = bus.CreateSender(FileNotice.Queue);
            await sender.SendMessageAsync(new ServiceBusMessage(BinaryData.FromObjectAsJson(notice))
            {
                ContentType = "application/json",
                Subject = "inbox.v1"
            }, ct);
            log.LogInformation("Queued inbox file {Blob} ({Size} bytes)", name, bytes.Length);
        }
        // Azure Monitor matches this trace before the host retries the trigger.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Failed to queue inbox file {Blob}", name);
            throw;
        }
    }
}

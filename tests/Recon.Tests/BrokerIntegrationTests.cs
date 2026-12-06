using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Recon.Api;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class BrokerIntegrationTests(SqlFixture fixture)
{
    [Fact]
    [Trait("Category", "Emulators")]
    public async Task InvalidNoticesDeadLetterAndACorrectedNoticeCommits()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var busConnection = Environment.GetEnvironmentVariable("Bus__Connection")
            ?? throw new InvalidOperationException("Run scripts/test.sh to start the Service Bus emulator.");
        var storageConnection = Environment.GetEnvironmentVariable("Storage__Connection")
            ?? throw new InvalidOperationException("Run scripts/test.sh to start Azurite.");
        await using var bus = new ServiceBusClient(busConnection);
        var storage = new BlobServiceClient(storageConnection);
        var container = storage.GetBlobContainerClient(FileNotice.Container);
        await container.CreateIfNotExistsAsync(cancellationToken: ct);
        var name = $"internal-broker-{Guid.NewGuid():N}.csv";
        var blob = container.GetBlobClient(name);
        var date = new DateOnly(2060, 4, 1);
        await using var db = fixture.Open();
        var aliases = new ReferenceData(db);
        await aliases.AddAsync(new(Side.Internal, ReferenceKind.Account, "BROKER", "AC", date, null), "test", ct);
        await aliases.AddAsync(new(Side.Internal, ReferenceKind.Security, "BROKER", "SEC", date, null), "test", ct);
        var data = BinaryData.FromString("kind,id,account,security,date,quantity,price,settlement\n" +
            "trade,BROKER-TRADE,BROKER,BROKER,2060-04-01,5,20,2060-04-02");
        await blob.UploadAsync(data, cancellationToken: ct);
        var goodDigest = FileNotice.Digest(data.ToArray());

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(bus);
        builder.Services.AddSingleton(storage);
        builder.Services.AddDbContext<ReconDb>(options => options.UseSqlServer(fixture.ConnectionString));
        builder.Services.AddScoped<Ingestion>();
        builder.Services.AddHostedService<InboxWorker>();
        using var worker = builder.Build();
        await worker.StartAsync(ct);
        try
        {
            await using var sender = bus.CreateSender(FileNotice.Queue);
            await using var deadLetters = bus.CreateReceiver(FileNotice.Queue, new ServiceBusReceiverOptions
            {
                SubQueue = SubQueue.DeadLetter
            });
            var wrongDigest = new string('0', 64);
            var malformed = new ServiceBusMessage("{") { Subject = "inbox.v1", MessageId = name + "-json" };
            var wrongSchema = Notice(goodDigest, "inbox.v2", "-schema");
            var tampered = Notice(wrongDigest, "inbox.v1", "-digest");
            await sender.SendMessagesAsync([malformed, wrongSchema, tampered], ct);

            var expected = new Dictionary<string, string?>
            {
                [malformed.MessageId] = null,
                [wrongSchema.MessageId] = "schema",
                [tampered.MessageId] = "digest"
            };
            while (expected.Count > 0)
            {
                var rejected = await deadLetters.ReceiveMessageAsync(TimeSpan.FromSeconds(10), ct);
                Assert.NotNull(rejected);
                Assert.Equal("InvalidFile", rejected.DeadLetterReason);
                Assert.True(expected.Remove(rejected.MessageId, out var description), rejected.MessageId);
                if (description is not null)
                    Assert.Contains(description, rejected.DeadLetterErrorDescription);
                await deadLetters.CompleteMessageAsync(rejected, ct);
            }

            Assert.False(await db.Receipts.AnyAsync(x => x.BlobName == name, ct));
            await sender.SendMessageAsync(Notice(goodDigest, "inbox.v1", "-corrected"), ct);
            Receipt? receipt;
            while ((receipt = await db.Receipts.AsNoTracking().SingleOrDefaultAsync(x => x.BlobName == name, ct)) is null)
                await Task.Delay(100, ct);
            Assert.Equal(goodDigest, receipt.Hash);
            Assert.Equal((1, 0), (receipt.Accepted, receipt.Rejected));
            var trade = await db.Records.SingleAsync(x => x.ReceiptId == receipt.Id, ct);
            Assert.Equal(("BROKER-TRADE", "AC", "SEC", 5m), (trade.ExternalId, trade.Account, trade.Security, trade.Quantity));
            Assert.Equal(1, await db.Audit.CountAsync(x => x.Entity == "receipt" && x.EntityId == receipt.Id, ct));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            await blob.DeleteIfExistsAsync();
        }

        ServiceBusMessage Notice(string digest, string subject, string suffix) =>
            new(BinaryData.FromObjectAsJson(new FileNotice(name, digest))) { Subject = subject, MessageId = name + suffix };
    }
}

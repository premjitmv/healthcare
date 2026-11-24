using System.Text.Json;
using Confluent.Kafka;
using Healthcare.Workflow.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Healthcare.Workflow.Infrastructure;

public sealed record Runtime(string Service, string Broker, string Simulator);

public sealed class EventBus(IServiceScopeFactory scopes, Runtime runtime, ILogger<EventBus> log) : BackgroundService
{
    private const string Topic = "healthcare.workflow.v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override Task ExecuteAsync(CancellationToken stop) =>
        runtime.Service == "interop" ? Task.Run(() => Consume(stop), stop) :
            Task.WhenAll(Publish(stop), Task.Run(() => Consume(stop), stop));

    private async Task Publish(CancellationToken stop)
    {
        using var producer = new ProducerBuilder<string, string>(new ProducerConfig
        {
            BootstrapServers = runtime.Broker, EnableIdempotence = true, MessageTimeoutMs = 5000
        }).Build();
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<Store>();
                await using var transaction = await db.Database.BeginTransactionAsync(stop);
                var locked = await db.Database.SqlQueryRaw<bool>(
                    "SELECT pg_try_advisory_xact_lock(13062) AS \"Value\"").SingleAsync(stop);
                if (locked)
                {
                    var rows = await db.Outbox.Where(row => row.PublishedAt == null)
                        .OrderBy(row => row.Sequence).Take(20).ToListAsync(stop);
                    foreach (var row in rows)
                    {
                        await producer.ProduceAsync(Topic, new() { Key = row.AggregateId.ToString(), Value = row.Payload }, stop);
                        row.PublishedAt = DateTimeOffset.UtcNow;
                    }
                    await db.SaveChangesAsync(stop);
                }
                await transaction.CommitAsync(stop);
            }
            catch (Exception error) when (!stop.IsCancellationRequested)
            {
                log.LogWarning("Outbox retry after {Failure}", error.GetType().Name);
            }
            await Task.Delay(500, stop);
        }
    }

    private async Task Consume(CancellationToken stop)
    {
        using var client = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = runtime.Broker, GroupId = $"healthcare-{runtime.Service}", AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false, AllowAutoCreateTopics = true
        }).Build();
        using var deadLetters = new ProducerBuilder<string, string>(new ProducerConfig
        {
            BootstrapServers = runtime.Broker, EnableIdempotence = true, MessageTimeoutMs = 5000
        }).Build();
        client.Subscribe(Topic);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var record = client.Consume(stop);
                    try
                    {
                        await Apply(record.Message.Value, stop);
                    }
                    catch (JsonException)
                    {
                        var diagnostic = JsonSerializer.Serialize(new
                        {
                            record.Topic, Partition = record.Partition.Value, Offset = record.Offset.Value,
                            Reason = "Invalid envelope"
                        }, Json);
                        await deadLetters.ProduceAsync(Topic + ".dlq", new() { Key = record.Message.Key, Value = diagnostic }, stop);
                    }
                    catch (Exception error) when (!stop.IsCancellationRequested)
                    {
                        log.LogWarning("Inbox retry after {Failure} at offset {Offset}", error.GetType().Name, record.Offset.Value);
                        client.Seek(record.TopicPartitionOffset);
                        await Task.Delay(1000, stop);
                        continue;
                    }
                    client.Commit(record);
                }
                catch (KafkaException error) when (!stop.IsCancellationRequested)
                {
                    log.LogWarning("Kafka consumer retry after {Failure}", error.Error.Code);
                    // Rejoin to resume from the committed offset if commit or DLQ publication failed.
                    client.Unsubscribe();
                    client.Subscribe(Topic);
                    await Task.Delay(1000, stop);
                }
            }
        }
        finally
        {
            client.Close();
        }
    }

    private async Task Apply(string payload, CancellationToken stop)
    {
        var message = JsonSerializer.Deserialize<WorkflowEvent>(payload, Json);
        if (message is not { Version: 1, Revision: > 0 } || message.EventId == Guid.Empty ||
            message.AggregateId == Guid.Empty || message.Journey is null)
            throw new JsonException("Invalid workflow envelope.");
        if (message.Origin == runtime.Service)
            return;
        await using var scope = scopes.CreateAsyncScope();
        if (runtime.Service == "interop")
        {
            await scope.ServiceProvider.GetRequiredService<FhirProjection>().Apply(message, stop);
            return;
        }
        var db = scope.ServiceProvider.GetRequiredService<Store>();
        if (await db.Inbox.FindAsync([message.EventId], stop) is not null)
            return;
        var snapshot = await db.Snapshots.FindAsync([message.AggregateId], stop);
        var data = JsonSerializer.Serialize(message.Journey, Json);
        if (snapshot is null)
            db.Snapshots.Add(new Snapshot { Id = message.AggregateId, Revision = message.Revision, Data = data });
        else if (snapshot.Revision < message.Revision)
        {
            snapshot.Revision = message.Revision;
            snapshot.Data = data;
        }
        db.Inbox.Add(new Inbox { Id = message.EventId });
        await db.SaveChangesAsync(stop);
    }
}

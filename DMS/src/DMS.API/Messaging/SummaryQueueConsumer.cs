using System.Text.Json;
using DMS.BLL.Exceptions;
using DMS.BLL.Interfaces.Services;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using static DMS.BLL.Dtos.DocumentSummaryResultDto;

namespace DMS.API.Messaging;

public sealed class SummaryQueueConsumer(RabbitMqConnection connection, IOptions<RabbitMqOptions> options, IServiceScopeFactory scopeFactory, ILogger<SummaryQueueConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var channel = await connection.Connection.CreateChannelAsync(cancellationToken: stoppingToken);
        var queue = options.Value.SummaryQueueName;
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: stoppingToken);
        await channel.BasicQosAsync(0, 1, false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            DocumentSummaryResult? result = null;
            try
            {
                result = JsonSerializer.Deserialize<DocumentSummaryResult>(delivery.Body.Span);
                if (result is null || result.DocumentId == Guid.Empty || string.IsNullOrWhiteSpace(result.Summary))
                    throw new JsonException("Summary message must contain a document ID and summary.");

                using var scope = scopeFactory.CreateScope();
                var documents = scope.ServiceProvider.GetRequiredService<IDocumentService>();
                await documents.SetSummaryAsync(result.DocumentId, result.Summary, stoppingToken);
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false);
            }
            catch (Exception ex) when (ex is JsonException or NotFoundException or ValidationException)
            {
                logger.LogWarning(ex, "Discarding invalid or obsolete summary for document {DocumentId} (delivery {DeliveryTag})", result?.DocumentId, delivery.DeliveryTag);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Closing the channel returns unacknowledged messages to the queue
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not store summary for document {DocumentId} (delivery {DeliveryTag}); retrying", result?.DocumentId, delivery.DeliveryTag);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);   // Just chose a random delay to avoid spamming the database
                    await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            }
        };

        await channel.BasicConsumeAsync(queue, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}

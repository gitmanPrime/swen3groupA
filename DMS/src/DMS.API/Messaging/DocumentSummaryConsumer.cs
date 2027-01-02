using System.Text.Json;
using DMS.BLL.Interfaces.Repositories;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using static DMS.BLL.Dtos.DocumentSummaryResultDto;

namespace DMS.API.Messaging;

public sealed class DocumentSummaryConsumer(
    RabbitMqConnection connection,
    IOptions<RabbitMqOptions> options,
    IServiceScopeFactory scopes,
    ILogger<DocumentSummaryConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var queue = options.Value.SummaryQueueName;
        await using var channel = await connection.Connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
            cancellationToken: stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            DocumentSummaryResult? result = null;

            try
            {
                result = JsonSerializer.Deserialize<DocumentSummaryResult>(delivery.Body.Span);
                if (result is null || result.DocumentId == Guid.Empty || string.IsNullOrWhiteSpace(result.Summary))
                    throw new JsonException("A document ID and a non-empty summary are required.");

                logger.LogInformation("Received summary for document {DocumentId} from queue {QueueName} (delivery {DeliveryTag})",
                    result.DocumentId, queue, delivery.DeliveryTag);

                await using var scope = scopes.CreateAsyncScope();
                var documents = scope.ServiceProvider.GetRequiredService<IDocumentRepository>();
                var updated = await documents.SaveSummaryAsync(result.DocumentId, result.Summary, stoppingToken);

                if (updated == 0)
                    logger.LogWarning(
                        "Ignoring summary for missing document {DocumentId} (delivery {DeliveryTag})",
                        result.DocumentId, delivery.DeliveryTag);
                else
                    logger.LogInformation("Saved summary for document {DocumentId}", result.DocumentId);
            }
            catch (JsonException)
            {
                logger.LogWarning(
                    "Discarding invalid summary for document {DocumentId} (delivery {DeliveryTag})",
                    result?.DocumentId, delivery.DeliveryTag);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, stoppingToken);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(
                    "Could not save summary for document {DocumentId} (delivery {DeliveryTag}). Retrying: {Retry}; error type {ErrorType}",
                    result?.DocumentId, delivery.DeliveryTag, !delivery.Redelivered, exception.GetType().Name);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: !delivery.Redelivered, stoppingToken);
                return;
            }

            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken);
        };

        await channel.BasicConsumeAsync(queue, autoAck: false, consumer, stoppingToken);
        logger.LogInformation("Summary consumer is listening to queue {QueueName}", queue);
        await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
    }
}

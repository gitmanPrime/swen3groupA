using DMS.BLL.Dtos;
using DMS.BLL.Exceptions;
using DMS.BLL.Interfaces.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace DMS.OcrWorker
{
    public class OcrWorker(
        IOptions<RabbitMqOptions> options,
        ILogger<OcrWorker> logger,
        IServiceScopeFactory serviceScopeFactory) : BackgroundService
    {
        private readonly RabbitMqOptions _options = options.Value;
        private readonly IServiceScopeFactory _serviceScopeFactory = serviceScopeFactory;

        internal sealed record OcrQueueTopology(
            string ResultExchange,
            string ResultRoutingKey,
            string? GenAiQueue);

        internal static OcrQueueTopology ValidateAndBuildTopology(RabbitMqOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);

            if (string.IsNullOrWhiteSpace(options.ResultQueueName) ||
                string.Equals(options.QueueName, options.ResultQueueName, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "RabbitMQ requires a result queue distinct from the OCR request queue.");
            }

            var genAiQueue = options.GenAiQueueName;
            if (!string.IsNullOrWhiteSpace(genAiQueue) &&
                (string.Equals(genAiQueue, options.QueueName, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(genAiQueue, options.ResultQueueName, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("The GenAI queue must be distinct from the OCR queues.");
            }

            var resultExchange = string.IsNullOrWhiteSpace(genAiQueue)
                ? string.Empty
                : $"{options.ResultQueueName}.fanout";
            var routingKey = resultExchange.Length == 0 ? options.ResultQueueName : string.Empty;

            return new OcrQueueTopology(resultExchange, routingKey, genAiQueue);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            logger.LogInformation("OCR Worker is starting...");

            var topology = ValidateAndBuildTopology(_options);
            var genAiQueue = topology.GenAiQueue;
            var resultExchange = topology.ResultExchange;

            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                ClientProvidedName = "dms-ocr-worker"
            };

            IConnection? connection = null;
            IChannel? channel = null;

            try
            {
                // Wait for RabbitMQ connection
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        connection = await factory.CreateConnectionAsync(stoppingToken);

                        channel = await connection.CreateChannelAsync(
                            new CreateChannelOptions(
                                publisherConfirmationsEnabled: true,
                                publisherConfirmationTrackingEnabled: true),
                            cancellationToken: stoppingToken);

                        await channel.QueueDeclareAsync(
                            queue: _options.QueueName,
                            durable: true,
                            exclusive: false,
                            autoDelete: false,
                            arguments: null,
                            cancellationToken: stoppingToken);

                        await channel.QueueDeclareAsync(
                            queue: _options.ResultQueueName,
                            durable: true,
                            exclusive: false,
                            autoDelete: false,
                            arguments: null,
                            cancellationToken: stoppingToken);

                        if (!string.IsNullOrWhiteSpace(genAiQueue))
                        {
                            await channel.ExchangeDeclareAsync(resultExchange, ExchangeType.Fanout, durable: true,
                                cancellationToken: stoppingToken);
                            await channel.QueueDeclareAsync(genAiQueue, durable: true, exclusive: false, autoDelete: false,
                                cancellationToken: stoppingToken);
                            await channel.QueueBindAsync(_options.ResultQueueName, resultExchange, string.Empty,
                                cancellationToken: stoppingToken);
                            await channel.QueueBindAsync(genAiQueue, resultExchange, string.Empty,
                                cancellationToken: stoppingToken);
                        }

                        // Process one message at a time
                        await channel.BasicQosAsync(
                            prefetchSize: 0,
                            prefetchCount: 1,
                            global: false,
                            cancellationToken: stoppingToken);

                        logger.LogInformation(
                            "Connected to RabbitMQ. Listening to queue '{QueueName}'...",
                            _options.QueueName);

                        break;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(
                            ex,
                            "Failed to connect to RabbitMQ at {HostName}:{Port}. Retrying in 5 seconds...",
                            _options.HostName,
                            _options.Port);

                        if (channel is not null)
                        {
                            await channel.DisposeAsync();
                            channel = null;
                        }

                        if (connection is not null)
                        {
                            await connection.DisposeAsync();
                            connection = null;
                        }

                        await Task.Delay(5000, stoppingToken);
                    }
                }

                if (channel is null)
                    return;

                var consumer = new AsyncEventingBasicConsumer(channel);

                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(
                        channel,
                        ea.Body,
                        ea.DeliveryTag,
                        ea.Redelivered,
                        topology,
                        stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: _options.QueueName,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            finally
            {
                if (channel is not null)
                {
                    await channel.DisposeAsync();
                }

                if (connection is not null)
                {
                    await connection.DisposeAsync();
                }

                logger.LogInformation("OCR Worker stopped.");
            }
        }

        internal async Task HandleMessageAsync(
            IChannel channel,
            ReadOnlyMemory<byte> body,
            ulong deliveryTag,
            bool redelivered,
            OcrQueueTopology topology,
            CancellationToken stoppingToken)
        {
            OcrRequest? ocrRequest = null;

            // Create an isolated temporary directory for each document
            var tempDirectory = Path.Combine(
                Path.GetTempPath(),
                $"dms-ocr-{Guid.NewGuid():N}");

            try
            {
                Directory.CreateDirectory(tempDirectory);

                ocrRequest = JsonSerializer.Deserialize<OcrRequest>(body.Span);

                if (ocrRequest is null || ocrRequest.DocumentId == Guid.Empty)
                {
                    throw new JsonException("OCR request must contain a valid document ID.");
                }

                logger.LogInformation(
                    "Received OCR request for document {DocumentId} from queue {QueueName} (delivery {DeliveryTag})",
                    ocrRequest.DocumentId,
                    _options.QueueName,
                    deliveryTag);

                using var scope = _serviceScopeFactory.CreateScope();

                var fileStorage = scope.ServiceProvider
                    .GetRequiredService<IFileStorage>();

                var storageKey = ocrRequest.StorageKey;
                if (string.IsNullOrWhiteSpace(storageKey))
                {
                    throw new JsonException("OCR request must contain a storage key.");
                }

                using var pdfStream = await fileStorage.OpenReadAsync(
                    storageKey,
                    stoppingToken);

                if (pdfStream is null)
                {
                    throw new FileNotFoundException(
                        $"Document with key {ocrRequest.StorageKey} could not be found.");
                }

                var tempPdfPath = Path.Combine(
                    tempDirectory,
                    "document.pdf");

                await using (var fileStream = new FileStream(
                    tempPdfPath,
                    FileMode.Create,
                    FileAccess.Write))
                {
                    await pdfStream.CopyToAsync(
                        fileStream,
                        stoppingToken);
                }

                logger.LogInformation(
                    "Successfully retrieved PDF stream for document {DocumentId}.",
                    ocrRequest.DocumentId);

                var imagePaths = await ConvertPdfToImagesAsync(
                    tempPdfPath,
                    tempDirectory,
                    stoppingToken);

                logger.LogInformation(
                    "Converted PDF into {PageCount} images for document {DocumentId}.",
                    imagePaths.Count,
                    ocrRequest.DocumentId);

                var extractedText = await ExtractTextFromImagesAsync(imagePaths, stoppingToken);

                logger.LogInformation(
                    "Successfully performed OCR for document {DocumentId}. Extracted {Length} characters.",
                    ocrRequest.DocumentId,
                    extractedText.Length);

                if (string.IsNullOrWhiteSpace(extractedText))
                {
                    logger.LogWarning(
                        "OCR produced no text for document {DocumentId}.",
                        ocrRequest.DocumentId);
                }

                var result = new OcrResult(ocrRequest.DocumentId, extractedText);

                await channel.BasicPublishAsync(
                    exchange: topology.ResultExchange,
                    routingKey: topology.ResultRoutingKey,
                    mandatory: true,
                    basicProperties: new BasicProperties
                    {
                        ContentType = "application/json",
                        Persistent = true
                    },
                    body: JsonSerializer.SerializeToUtf8Bytes(result),
                    cancellationToken: stoppingToken);

                logger.LogInformation("Published OCR result for document {DocumentId} to exchange {Exchange} with routing key {RoutingKey}",
                    ocrRequest.DocumentId, topology.ResultExchange, topology.ResultRoutingKey);
                await channel.BasicAckAsync(deliveryTag, multiple: false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    "OCR processing cancelled for document {DocumentId}.",
                    ocrRequest?.DocumentId);

                try
                {
                    await channel.BasicNackAsync(
                        deliveryTag,
                        multiple: false,
                        requeue: true);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not requeue cancelled OCR message for document {DocumentId} (delivery {DeliveryTag})", ocrRequest?.DocumentId, deliveryTag);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(
                    "Failed to process OCR message for document {DocumentId} from queue {QueueName} (delivery {DeliveryTag}); requeue: {Retry}; error type {ErrorType}",
                    ocrRequest?.DocumentId,
                    _options.QueueName,
                    deliveryTag,
                    ex is FileStorageException && !redelivered, ex.GetType().Name);

                try
                {
                    await channel.BasicNackAsync(
                        deliveryTag,
                        multiple: false,
                        requeue: ex is FileStorageException && !redelivered);
                }
                catch (Exception nackException)
                {
                    logger.LogError(nackException, "Failed to reject OCR message for document {DocumentId} (delivery {DeliveryTag})", ocrRequest?.DocumentId, deliveryTag);
                }
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDirectory))
                    {
                        Directory.Delete(tempDirectory, recursive: true);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to clean up temporary OCR directory for document {DocumentId}", ocrRequest?.DocumentId);
                }
            }
        }

        // Converts all pages of a PDF into PNG images using Ghostscript
        internal protected virtual async Task<List<string>> ConvertPdfToImagesAsync(
            string pdfPath,
            string outputDirectory,
            CancellationToken cancellationToken)
        {
            var outputPattern = Path.Combine(
                outputDirectory,
                "page-%04d.png");

            var startInfo = new ProcessStartInfo
            {
                FileName = "gs",
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            startInfo.ArgumentList.Add("-dSAFER");
            startInfo.ArgumentList.Add("-dBATCH");
            startInfo.ArgumentList.Add("-dNOPAUSE");
            startInfo.ArgumentList.Add("-sDEVICE=pnggray");
            startInfo.ArgumentList.Add("-r300");
            startInfo.ArgumentList.Add($"-sOutputFile={outputPattern}");
            startInfo.ArgumentList.Add(pdfPath);

            using var process = new Process { StartInfo = startInfo };

            if (!process.Start())
            {
                throw new InvalidOperationException("Failed to start Ghostscript.");
            }

            using var registration = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Process may already have exited
                }
            });

            var errorTask = process.StandardError.ReadToEndAsync();

            await process.WaitForExitAsync(cancellationToken);

            var errorOutput = await errorTask;

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"Ghostscript failed with exit code {process.ExitCode}: {errorOutput}");
            }

            var imagePaths = Directory
                .GetFiles(outputDirectory, "page-*.png")
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();

            if (imagePaths.Count == 0)
            {
                throw new InvalidOperationException(
                    "Ghostscript did not generate any PDF page images.");
            }

            return imagePaths;
        }

        // Extracts text from all generated page images using Tesseract.
        internal protected virtual async Task<string> ExtractTextFromImagesAsync(
            List<string> imagePaths,
            CancellationToken cancellationToken)
        {
            var extractedPages = new List<string>();

            for (int i = 0; i < imagePaths.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var startInfo = new ProcessStartInfo
                {
                    FileName = "tesseract",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                startInfo.ArgumentList.Add(imagePaths[i]);
                startInfo.ArgumentList.Add("stdout");
                startInfo.ArgumentList.Add("-l");
                startInfo.ArgumentList.Add("deu+eng");

                using var process = new Process { StartInfo = startInfo };

                if (!process.Start())
                    throw new InvalidOperationException("Failed to start Tesseract.");

                using var registration = cancellationToken.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch { }
                });

                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

                await process.WaitForExitAsync(cancellationToken);

                var pageText = await outputTask;
                var errorOutput = await errorTask;

                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"Tesseract failed with exit code {process.ExitCode}: {errorOutput}");
                }

                if (!string.IsNullOrWhiteSpace(pageText))
                {
                    extractedPages.Add(pageText.Trim());
                }
            }

            return string.Join("\n\n", extractedPages);
        }
    }
}

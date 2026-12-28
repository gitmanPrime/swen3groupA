using System.Reflection;
using System.Text;
using System.Text.Json;
using DMS.API.Messaging;
using DMS.BLL.Dtos;
using DMS.OcrWorker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Xunit;
using RabbitMqOptions = DMS.API.Messaging.RabbitMqOptions;

namespace DMS.GenAiWorker.UnitTests;

public sealed class GenAiWorkerTests
{
    private static GenAiWorker CreateSut(
        IGenAiSummarizer summarizer,
        RabbitMqOptions? options = null)
    {
        var opts = Options.Create(options ?? new RabbitMqOptions
        {
            QueueName = "ocr-results",
            SummaryQueueName = "summary-results",
            HostName = "localhost",
            Port = 5672
        });

        var services = new ServiceCollection();
        services.AddScoped<IGenAiSummarizer>(_ => summarizer);
        var provider = services.BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        return new GenAiWorker(opts, NullLogger<GenAiWorker>.Instance, scopeFactory);
    }

    [Fact]
    public void ValidateQueueConfiguration_ValidConfig_DoesNotThrow()
    {
        var worker = CreateSut(
            new FakeSummarizer((_, _) => Task.FromResult("ok")),
            new RabbitMqOptions
            {
                QueueName = "ocr-results",
                SummaryQueueName = "summary-results"
            });

        var ex = Record.Exception(() => worker.ValidateQueueConfiguration());
        Assert.Null(ex);
    }

    [Theory]
    [InlineData("ocr-results", "ocr-results")]
    [InlineData("ocr-results", "")]
    [InlineData("ocr-results", "   ")]
    public void ValidateQueueConfiguration_InvalidConfig_Throws(string inputQueue, string summaryQueue)
    {
        var worker = CreateSut(
            new FakeSummarizer((_, _) => Task.FromResult("ok")),
            new RabbitMqOptions { QueueName = inputQueue, SummaryQueueName = summaryQueue });

        Assert.Throws<InvalidOperationException>(() => worker.ValidateQueueConfiguration());
    }

    [Fact]
    public async Task HandleMessageAsync_ValidPayload_PublishesSummaryAndAcks()
    {
        var docId = Guid.NewGuid();
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrResult(docId, "Rechnungstext"));
        var channel = ChannelProxy.Create();
        var worker = CreateSut(new FakeSummarizer((_, _) => Task.FromResult("Kurzfassung")));

        await worker.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 42, CancellationToken.None);

        Assert.Null(channel.LastError);
        Assert.Equal(1, channel.PublishCount);
        Assert.Equal("summary-results", channel.LastRoutingKey);
        Assert.NotNull(channel.LastPublishedBody);
        Assert.Equal(1, channel.AckCount);
        Assert.Equal((ulong)42, channel.LastAckTag);
        Assert.Equal(0, channel.NackCount);
    }

    [Fact]
    public async Task HandleMessageAsync_EmptyText_SkipsSummarizerAndAcks()
    {
        var docId = Guid.NewGuid();
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrResult(docId, "   "));
        var channel = ChannelProxy.Create();
        var summarizerCalls = 0;
        var worker = CreateSut(new FakeSummarizer((_, _) =>
        {
            summarizerCalls++;
            return Task.FromResult("unused");
        }));

        await worker.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 7, CancellationToken.None);

        Assert.Equal(0, summarizerCalls);
        Assert.Equal(0, channel.PublishCount);
        Assert.Equal(1, channel.AckCount);
        Assert.Equal((ulong)7, channel.LastAckTag);
    }

    [Fact]
    public async Task HandleMessageAsync_InvalidJson_NacksWithoutRequeue()
    {
        var body = Encoding.UTF8.GetBytes("{invalid");
        var channel = ChannelProxy.Create();
        var worker = CreateSut(new FakeSummarizer((_, _) => Task.FromResult("unused")));

        await worker.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 7, CancellationToken.None);

        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_NullJsonPayload_DoesNotPublish()
    {
        var body = Encoding.UTF8.GetBytes("null");
        var channel = ChannelProxy.Create();
        var calls = 0;
        var worker = CreateSut(new FakeSummarizer((_, _) =>
        {
            calls++;
            return Task.FromResult("unused");
        }));

        await worker.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 7, CancellationToken.None);

        Assert.Equal(0, calls);
        Assert.Equal(0, channel.PublishCount);
    }

    [Fact]
    public async Task HandleMessageAsync_Timeout_NacksWithoutRequeue()
    {
        var docId = Guid.NewGuid();
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrResult(docId, "Text"));
        var channel = ChannelProxy.Create();
        var worker = CreateSut(new FakeSummarizer((_, _) => throw new TimeoutException("boom")));

        await worker.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 7, CancellationToken.None);

        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_SummarizerThrows_NacksWithoutRequeue()
    {
        var docId = Guid.NewGuid();
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrResult(docId, "Text"));
        var channel = ChannelProxy.Create();
        var worker = CreateSut(new FakeSummarizer((_, _) => throw new InvalidOperationException("gemini down")));

        await worker.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 7, CancellationToken.None);

        Assert.Equal(0, channel.PublishCount);
        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_OperationCanceledWithoutStoppingToken_NacksWithoutRequeue()
    {
        var docId = Guid.NewGuid();
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrResult(docId, "Text"));
        var channel = ChannelProxy.Create();
        var worker = CreateSut(new FakeSummarizer((_, _) => throw new OperationCanceledException()));

        await worker.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 7, CancellationToken.None);

        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_CancelledStoppingToken_NacksWithRequeue()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var docId = Guid.NewGuid();
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrResult(docId, "Text"));
        var channel = ChannelProxy.Create();
        var worker = CreateSut(new FakeSummarizer((_, _) => throw new OperationCanceledException()));

        await worker.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 7, cts.Token);

        Assert.Equal(1, channel.NackCount);
        Assert.True(channel.LastNackRequeue);
    }

    private sealed class FakeSummarizer(Func<string, CancellationToken, Task<string>> handler) : IGenAiSummarizer
    {
        public Task<string> SummarizeAsync(string extractedText, CancellationToken cancellationToken = default)
            => handler(extractedText, cancellationToken);
    }

    public class ChannelProxy : DispatchProxy
    {
        public int PublishCount { get; private set; }
        public string? LastRoutingKey { get; private set; }
        public ReadOnlyMemory<byte>? LastPublishedBody { get; private set; }
        public int AckCount { get; private set; }
        public ulong LastAckTag { get; private set; }
        public int NackCount { get; private set; }
        public bool LastNackRequeue { get; private set; }
        public Exception? LastError { get; private set; }

        public static ChannelProxy Create()
        {
            var proxy = Create<IChannel, ChannelProxy>();
            return (ChannelProxy)(object)proxy;
        }

        public IChannel AsChannel() => (IChannel)(object)this;

        private static object? CreateDefaultAsyncResult(Type returnType)
        {
            if (returnType == typeof(ValueTask))
                return default(ValueTask);

            if (returnType == typeof(Task))
                return Task.CompletedTask;

            if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
            {
                var resultType = returnType.GetGenericArguments()[0];
                var defaultVal = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
                var vtType = typeof(ValueTask<>).MakeGenericType(resultType);
                return Activator.CreateInstance(vtType, defaultVal);
            }

            if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var resultType = returnType.GetGenericArguments()[0];
                var defaultVal = resultType.IsValueType ? Activator.CreateInstance(resultType) : null;
                return typeof(Task)
                    .GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(resultType)
                    .Invoke(null, [defaultVal]);
            }

            return null;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            try
            {
                var name = targetMethod.Name;

                if (name.StartsWith(nameof(IChannel.BasicPublishAsync), StringComparison.Ordinal))
                {
                    PublishCount++;
                    LastRoutingKey = args is { Length: > 1 } ? args[1] as string : null;
                    if (args is { Length: > 4 })
                    {
                        LastPublishedBody = args[4] switch
                        {
                            ReadOnlyMemory<byte> rom => rom,
                            byte[] bytes => bytes,
                            _ => LastPublishedBody
                        };
                    }
                    return CreateDefaultAsyncResult(targetMethod.ReturnType);
                }

                if (name.StartsWith(nameof(IChannel.BasicAckAsync), StringComparison.Ordinal))
                {
                    AckCount++;
                    LastAckTag = args is { Length: > 0 } && args[0] is ulong tag ? tag : 0;
                    return CreateDefaultAsyncResult(targetMethod.ReturnType);
                }

                if (name.StartsWith(nameof(IChannel.BasicNackAsync), StringComparison.Ordinal))
                {
                    NackCount++;
                    LastNackRequeue = args is { Length: > 2 } && args[2] is bool req && req;
                    return CreateDefaultAsyncResult(targetMethod.ReturnType);
                }

                return CreateDefaultAsyncResult(targetMethod.ReturnType);
            }
            catch (Exception ex)
            {
                LastError = ex;
                throw;
            }
        }
    }
}

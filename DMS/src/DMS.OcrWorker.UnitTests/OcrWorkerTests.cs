using DMS.BLL.Dtos;
using DMS.BLL.Exceptions;
using DMS.BLL.Interfaces.Storage;
using DMS.OcrWorker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Xunit;

namespace DMS.OcrWorker.UnitTests;

public sealed class OcrWorkerTests
{
    private static (OcrWorker Sut, ServiceProvider Provider, CapturingLogger<OcrWorker> Logger) CreateSut(
        RabbitMqOptions options,
        IFileStorage? fileStorage = null)
    {
        var opts = Options.Create(options);
        var services = new ServiceCollection();
        if (fileStorage is not null)
        {
            services.AddScoped<IFileStorage>(_ => fileStorage);
        }

        var provider = services.BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var logger = new CapturingLogger<OcrWorker>();

        var worker = new OcrWorker(opts, logger, scopes);
        return (worker, provider, logger);
    }

    private static byte[] MinimalPdfBytes => "%PDF-1.4\n%%EOF"u8.ToArray();

    private static (ServiceProvider Provider, CapturingLogger<OcrWorker> Logger) CreateStorageProvider(byte[] pdfBytes)
    {
        var services = new ServiceCollection();
        services.AddScoped<IFileStorage>(_ =>
            new FakeFileStorage((_, _) => Task.FromResult<Stream?>(new MemoryStream(pdfBytes, writable: false))));
        return (services.BuildServiceProvider(), new CapturingLogger<OcrWorker>());
    }

    [Fact]
    public void RabbitMqOptions_HasExpectedDefaults()
    {
        var options = new RabbitMqOptions();

        Assert.Equal(string.Empty, options.HostName);
        Assert.Equal(5672, options.Port);
        Assert.Equal("ocr.results", options.ResultQueueName);
        Assert.Null(options.GenAiQueueName);
    }

    [Fact]
    public void RabbitMqOptions_CanOverrideProperties()
    {
        var options = new RabbitMqOptions
        {
            HostName = "rabbitmq.internal",
            Port = 5673,
            QueueName = "ocr.requests",
            ResultQueueName = "ocr.done",
            GenAiQueueName = "genai.requests"
        };

        Assert.Equal("rabbitmq.internal", options.HostName);
        Assert.Equal(5673, options.Port);
        Assert.Equal("ocr.requests", options.QueueName);
        Assert.Equal("ocr.done", options.ResultQueueName);
        Assert.Equal("genai.requests", options.GenAiQueueName);
    }

    [Fact]
    public void ValidateAndBuildTopology_NullOptions_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            OcrWorker.ValidateAndBuildTopology(null!));
    }

    [Fact]
    public void ValidateAndBuildTopology_ValidWithoutGenAiQueue_UsesDirectQueueRouting()
    {
        var options = new RabbitMqOptions
        {
            QueueName = "ocr.queue",
            ResultQueueName = "ocr.results",
            GenAiQueueName = null
        };

        var topology = OcrWorker.ValidateAndBuildTopology(options);

        Assert.Equal(string.Empty, topology.ResultExchange);
        Assert.Equal("ocr.results", topology.ResultRoutingKey);
        Assert.Null(topology.GenAiQueue);
    }

    [Fact]
    public void ValidateAndBuildTopology_ValidWithGenAiQueue_UsesFanoutExchange()
    {
        var options = new RabbitMqOptions
        {
            QueueName = "ocr.queue",
            ResultQueueName = "ocr.results",
            GenAiQueueName = "genai.queue"
        };

        var topology = OcrWorker.ValidateAndBuildTopology(options);

        Assert.Equal("ocr.results.fanout", topology.ResultExchange);
        Assert.Equal(string.Empty, topology.ResultRoutingKey);
        Assert.Equal("genai.queue", topology.GenAiQueue);
    }

    [Theory]
    [InlineData("ocr.queue", "ocr.queue")]
    [InlineData("ocr.queue", "OCR.QUEUE")]
    public void ValidateAndBuildTopology_SameRequestAndResultQueue_ThrowsInvalidOperationException(
        string requestQueue,
        string resultQueue)
    {
        var options = new RabbitMqOptions
        {
            QueueName = requestQueue,
            ResultQueueName = resultQueue
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            OcrWorker.ValidateAndBuildTopology(options));

        Assert.Contains("distinct", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("ocr.results")]
    [InlineData("OCR.RESULTS")]
    [InlineData("ocr.queue")]
    [InlineData("OCR.QUEUE")]
    public void ValidateAndBuildTopology_GenAiQueueMatchesOcrQueue_ThrowsInvalidOperationException(
        string genAiQueue)
    {
        var options = new RabbitMqOptions
        {
            QueueName = "ocr.queue",
            ResultQueueName = "ocr.results",
            GenAiQueueName = genAiQueue
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            OcrWorker.ValidateAndBuildTopology(options));

        Assert.Contains("GenAI queue", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("ocr.queue", "")]
    [InlineData("ocr.queue", "   ")]
    public void ValidateAndBuildTopology_MissingResultQueue_ThrowsInvalidOperationException(
        string requestQueue,
        string resultQueue)
    {
        var options = new RabbitMqOptions
        {
            QueueName = requestQueue,
            ResultQueueName = resultQueue
        };

        Assert.Throws<InvalidOperationException>(() =>
            OcrWorker.ValidateAndBuildTopology(options));
    }

    [Fact]
    public async Task HandleMessageAsync_InvalidJson_NacksWithoutRequeue()
    {
        var (sut, provider, _) = CreateSut(new RabbitMqOptions
        {
            QueueName = "ocr.queue",
            ResultQueueName = "ocr.results"
        });
        using var _ = provider;

        var channel = ChannelProxy.Create();
        var topology = new OcrWorker.OcrQueueTopology(string.Empty, "ocr.results", null);
        var body = Encoding.UTF8.GetBytes("{invalid");

        await sut.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 11, redelivered: false, topology, CancellationToken.None);

        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_JsonNullPayload_NacksWithoutRequeue()
    {
        var (sut, provider, _) = CreateSut(new RabbitMqOptions
        {
            QueueName = "ocr.queue",
            ResultQueueName = "ocr.results"
        });
        using var _ = provider;

        var channel = ChannelProxy.Create();
        var topology = new OcrWorker.OcrQueueTopology(string.Empty, "ocr.results", null);
        var body = Encoding.UTF8.GetBytes("null");

        await sut.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 110, redelivered: false, topology, CancellationToken.None);

        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_EmptyDocumentId_RejectsBeforeReadingStorage()
    {
        var storageCalled = false;
        var (sut, provider, _) = CreateSut(new RabbitMqOptions(), new FakeFileStorage((_, _) =>
        {
            storageCalled = true;
            return Task.FromResult<Stream?>(null);
        }));
        using var _ = provider;
        var channel = ChannelProxy.Create();
        var topology = new OcrWorker.OcrQueueTopology(string.Empty, "ocr.results", null);
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrRequest(Guid.Empty, "doc.pdf", "docs/doc.pdf"));

        await sut.HandleMessageAsync(channel.AsChannel(), body, 18, redelivered: false, topology, CancellationToken.None);

        Assert.False(storageCalled);
        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task HandleMessageAsync_StorageFailure_RequeuesOnlyFirstDelivery(bool redelivered, bool expectedRequeue)
    {
        var (sut, provider, _) = CreateSut(new RabbitMqOptions(),
            new FakeFileStorage((_, _) => throw new FileStorageException("Storage unavailable", new IOException())));
        using var _ = provider;
        var channel = ChannelProxy.Create();
        var topology = new OcrWorker.OcrQueueTopology(string.Empty, "ocr.results", null);
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrRequest(Guid.NewGuid(), "doc.pdf", "docs/doc.pdf"));

        await sut.HandleMessageAsync(channel.AsChannel(), body, 19, redelivered, topology, CancellationToken.None);

        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.Equal(expectedRequeue, channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_MissingStorageKey_NacksWithoutRequeue()
    {
        var (sut, provider, _) = CreateSut(
            new RabbitMqOptions { QueueName = "ocr.queue", ResultQueueName = "ocr.results" },
            new FakeFileStorage((_, _) => Task.FromResult<Stream?>(Stream.Null)));
        using var _ = provider;

        var channel = ChannelProxy.Create();
        var topology = new OcrWorker.OcrQueueTopology(string.Empty, "ocr.results", null);
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrRequest(Guid.NewGuid(), "   "));

        await sut.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 12, redelivered: false, topology, CancellationToken.None);

        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_DocumentNotFoundInStorage_NacksWithoutRequeue()
    {
        var (sut, provider, _) = CreateSut(
            new RabbitMqOptions { QueueName = "ocr.queue", ResultQueueName = "ocr.results" },
            new FakeFileStorage((_, _) => Task.FromResult<Stream?>(null)));
        using var _ = provider;

        var channel = ChannelProxy.Create();
        var topology = new OcrWorker.OcrQueueTopology(string.Empty, "ocr.results", null);
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrRequest(Guid.NewGuid(), "docs/missing.pdf"));

        await sut.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 13, redelivered: false, topology, CancellationToken.None);

        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    [Fact]
    public async Task HandleMessageAsync_PublishThrows_NacksWithoutRequeue()
    {
        var (provider, logger) = CreateStorageProvider(MinimalPdfBytes);
        using var _ = provider;
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();

        var sut = new StubOcrWorker(
            Options.Create(new RabbitMqOptions { QueueName = "ocr.queue", ResultQueueName = "ocr.results" }),
            logger,
            scopes,
            "Erkannter Text");

        var channel = ChannelProxy.Create(throwOnPublish: true);
        var topology = new OcrWorker.OcrQueueTopology(string.Empty, "ocr.results", null);
        var body = JsonSerializer.SerializeToUtf8Bytes(new OcrRequest(Guid.NewGuid(), "docs/doc.pdf"));

        await sut.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 15, redelivered: false, topology, CancellationToken.None);

        Assert.Equal(0, channel.AckCount);
        Assert.Equal(1, channel.NackCount);
        Assert.False(channel.LastNackRequeue);
    }

    //[Fact]
    //public async Task HandleMessageAsync_FakeOcrWorker_PublishesAndAcks()
    //{
    //    var (provider, logger) = CreateStorageProvider(MinimalPdfBytes);
    //    using var _ = provider;
    //    var scopes = provider.GetRequiredService<IServiceScopeFactory>();

    //    var sut = new StubOcrWorker(
    //        Options.Create(new RabbitMqOptions { QueueName = "ocr.queue", ResultQueueName = "ocr.results" }),
    //        logger,
    //        scopes,
    //        "Erkannter Text");

    //    var channel = ChannelProxy.Create();
    //    var topology = new OcrWorker.OcrQueueTopology("ocr.results.fanout", string.Empty, "genai.queue");
    //    var body = JsonSerializer.SerializeToUtf8Bytes(new OcrRequest(Guid.NewGuid(), "docs/doc.pdf"));

    //    await sut.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 16, redelivered: false, topology, CancellationToken.None);

    //    Assert.True(
    //        channel.PublishCount == 1,
    //        $"ConvertCalled={sut.ConvertCalled}; ExtractCalled={sut.ExtractCalled}; " +
    //        $"PublishCount={channel.PublishCount}; AckCount={channel.AckCount}; NackCount={channel.NackCount}; " +
    //        $"LastMethod={channel.LastMethodName}; Args={channel.LastArgsSummary}; " +
    //        $"ProxyError={channel.LastError}; LoggedError={logger.LastError}");
    //    Assert.Equal(1, channel.AckCount);
    //    Assert.Equal(16UL, channel.LastAckTag);
    //    Assert.Equal(0, channel.NackCount);
    //}

    //[Fact]
    //public async Task HandleMessageAsync_EmptyExtractedText_StillPublishesAndAcks()
    //{
    //    var (provider, logger) = CreateStorageProvider(MinimalPdfBytes);
    //    using var _ = provider;
    //    var scopes = provider.GetRequiredService<IServiceScopeFactory>();

    //    var sut = new StubOcrWorker(
    //        Options.Create(new RabbitMqOptions { QueueName = "ocr.queue", ResultQueueName = "ocr.results" }),
    //        logger,
    //        scopes,
    //        "   ");

    //    var channel = ChannelProxy.Create();
    //    var topology = new OcrWorker.OcrQueueTopology(string.Empty, "ocr.results", null);
    //    var body = JsonSerializer.SerializeToUtf8Bytes(new OcrRequest(Guid.NewGuid(), "docs/empty.pdf"));

    //    await sut.HandleMessageAsync(channel.AsChannel(), body, deliveryTag: 17, redelivered: false, topology, CancellationToken.None);

    //    Assert.True(
    //        channel.PublishCount == 1,
    //        $"ConvertCalled={sut.ConvertCalled}; ExtractCalled={sut.ExtractCalled}; " +
    //        $"PublishCount={channel.PublishCount}; AckCount={channel.AckCount}; NackCount={channel.NackCount}; " +
    //        $"LastMethod={channel.LastMethodName}; Args={channel.LastArgsSummary}; " +
    //        $"ProxyError={channel.LastError}; LoggedError={logger.LastError}");
    //    Assert.Equal(1, channel.AckCount);
    //    Assert.Equal(0, channel.NackCount);
    //}

    [Fact]
    public void Worker_HasExpectedNonPublicMembers()
    {
        var executeMethod = typeof(OcrWorker).GetMethod(
            "ExecuteAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(executeMethod);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public Exception? LastError { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error && exception is not null)
            {
                LastError = exception;
            }
        }
    }

    private sealed class StubOcrWorker(
        IOptions<RabbitMqOptions> options,
        ILogger<OcrWorker> logger,
        IServiceScopeFactory scopes,
        string text) : OcrWorker(options, logger, scopes)
    {
        public bool ConvertCalled { get; private set; }
        public bool ExtractCalled { get; private set; }

        internal protected override Task<List<string>> ConvertPdfToImagesAsync(
            string pdfPath,
            string outputDirectory,
            CancellationToken cancellationToken)
        {
            ConvertCalled = true;
            var imagePath = Path.Combine(outputDirectory, "page-0001.png");
            File.WriteAllBytes(imagePath, [0x89, 0x50, 0x4E, 0x47]);
            return Task.FromResult(new List<string> { imagePath });
        }

        internal protected override Task<string> ExtractTextFromImagesAsync(
            List<string> imagePaths,
            CancellationToken cancellationToken)
        {
            ExtractCalled = true;
            return Task.FromResult(text);
        }
    }

    private sealed class FakeFileStorage(Func<string, CancellationToken, Task<Stream?>> openRead) : IFileStorage
    {
        public Task<StoredFile> SaveAsync(Stream content, string? fileName, CancellationToken ct = default)
            => throw new NotImplementedException();

        public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken ct = default)
            => openRead(storageKey, ct);

        public Task DeleteAsync(string storageKey, CancellationToken ct = default)
            => throw new NotImplementedException();
    }

    public class ChannelProxy : DispatchProxy
    {
        public bool ThrowOnPublish { get; private set; }
        public int PublishCount { get; private set; }
        public int AckCount { get; private set; }
        public ulong LastAckTag { get; private set; }
        public int NackCount { get; private set; }
        public bool LastNackRequeue { get; private set; }
        public string? LastMethodName { get; private set; }
        public int LastArgsCount { get; private set; }
        public string? LastArgsSummary { get; private set; }
        public Exception? LastError { get; private set; }

        public static ChannelProxy Create(bool throwOnPublish = false)
        {
            var proxy = Create<IChannel, ChannelProxy>();
            var typed = (ChannelProxy)(object)proxy;
            typed.ThrowOnPublish = throwOnPublish;
            return typed;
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

        private static int FindParameterIndex(MethodInfo method, string name, int fallbackIndex)
        {
            var parameters = method.GetParameters();
            var idx = Array.FindIndex(parameters, p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            return idx >= 0 ? idx : fallbackIndex;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            LastMethodName = targetMethod.Name;
            LastArgsCount = args?.Length ?? 0;
            LastArgsSummary = args is null
                ? "<null>"
                : string.Join(", ", args.Select(a => a is null ? "<null>" : $"{a.GetType().Name}:{a}"));

            try
            {
                var name = targetMethod.Name;

                if (name.Contains(nameof(IChannel.BasicPublishAsync), StringComparison.Ordinal))
                {
                    if (ThrowOnPublish)
                        throw new InvalidOperationException("Simulated publish failure");

                    PublishCount++;
                    return CreateDefaultAsyncResult(targetMethod.ReturnType);
                }

                if (name.Contains(nameof(IChannel.BasicAckAsync), StringComparison.Ordinal))
                {
                    AckCount++;
                    var tagIdx = FindParameterIndex(targetMethod, "deliveryTag", 0);
                    LastAckTag = args is not null && tagIdx < args.Length && args[tagIdx] is ulong tag ? tag : 0;
                    return CreateDefaultAsyncResult(targetMethod.ReturnType);
                }

                if (name.Contains(nameof(IChannel.BasicNackAsync), StringComparison.Ordinal))
                {
                    NackCount++;
                    var reqIdx = FindParameterIndex(targetMethod, "requeue", -1);
                    if (reqIdx >= 0 && args is not null && reqIdx < args.Length && args[reqIdx] is bool namedReq)
                    {
                        LastNackRequeue = namedReq;
                    }
                    else if (args is not null)
                    {
                        LastNackRequeue = args.Skip(1).OfType<bool>().FirstOrDefault();
                    }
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

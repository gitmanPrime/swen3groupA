using System.Text.Json;
using DMS.API.Middleware;
using DMS.BLL.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;

namespace DMS.API.UnitTests.Middleware;

public class ExceptionHandlingMiddlewareTests
{
    public static IEnumerable<object[]> MappedExceptions =>
    [
        [new NotFoundException("Document", Guid.NewGuid()), 404, "Not Found"],
        [new ConflictException("Already exists."), 409, "Conflict"],
        [new ValidationException("fileName", "Required."), 400, "Validation Failed"],
        [new MessagingException("RabbitMQ is unavailable."), 503, "Messaging Service Error"],
        [new FileStorageException("Could not store the document.", new IOException()), 503, "Document Storage Unavailable"],
        [new BadHttpRequestException("Malformed request."), 400, "Bad Request"],
        [new SearchServiceException("Search failed.", new HttpRequestException()), 503, "Search Service Unavailable"],
        [new DatabaseException("Database failure.", new Exception()), 500, "Internal Server Error"],
    ];

    [Theory]
    [MemberData(nameof(MappedExceptions))]
    public async Task InvokeAsync_MapsKnownExceptions(
        Exception exception, int expectedStatus, string expectedTitle)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var middleware = new ExceptionHandlingMiddleware(
            _ => Task.FromException(exception),
            NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(expectedStatus, context.Response.StatusCode);

        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(expectedTitle, body.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task InvokeAsync_UnexpectedException_ReturnsSafe500Response()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var middleware = new ExceptionHandlingMiddleware(
            _ => Task.FromException(new IOException("RabbitMQ credentials leaked")),
            NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);

        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("Internal Server Error", body.RootElement.GetProperty("title").GetString());
        Assert.Equal(
            "An unexpected error occurred. Please try again later.",
            body.RootElement.GetProperty("detail").GetString());
    }
    [Fact]
    public async Task InvokeAsync_UnexpectedException_LogsRequestIdWithoutExceptionDetails()
    {
        var context = new DefaultHttpContext { TraceIdentifier = "request-123" };
        context.Response.Body = new MemoryStream();
        var logger = new RecordingLogger();
        var middleware = new ExceptionHandlingMiddleware(
            _ => Task.FromException(new IOException("secret document content")), logger);

        await middleware.InvokeAsync(context);

        Assert.Equal(LogLevel.Error, logger.Level);
        Assert.Contains("request-123", logger.Message);
        Assert.Contains("IOException", logger.Message);
        Assert.DoesNotContain("secret document content", logger.Message);
        Assert.Null(logger.Exception);
    }

    private sealed class RecordingLogger : ILogger<ExceptionHandlingMiddleware>
    {
        public LogLevel Level { get; private set; }
        public string Message { get; private set; } = "";
        public Exception? Exception { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Level = logLevel;
            Message = formatter(state, exception);
            Exception = exception;
        }
    }

    [Fact]
    public async Task InvokeAsync_RequestCancelled_PropagatesCancellation()
    {
        var context = new DefaultHttpContext
        {
            RequestAborted = new CancellationToken(true)
        };

        var error = new OperationCanceledException(context.RequestAborted);

        var middleware = new ExceptionHandlingMiddleware(
            _ => Task.FromException(error),
            NullLogger<ExceptionHandlingMiddleware>.Instance);

        var exception = await Assert.ThrowsAsync<OperationCanceledException>(
            () => middleware.InvokeAsync(context));

        Assert.Same(error, exception);
    }
}

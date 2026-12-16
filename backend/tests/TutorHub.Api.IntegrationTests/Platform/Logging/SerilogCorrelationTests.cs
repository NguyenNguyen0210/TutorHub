using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using TutorHub.Api.Exceptions;
using TutorHub.Api.Logging;
using ILogger = Serilog.ILogger;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Serilog boot + correlation enrichment. The middleware log-context
/// assertions run on <see cref="DefaultHttpContext"/> with a local in-memory
/// Serilog sink (no static logger, no Docker); the boot cases prove the API
/// serves traffic with console logging enabled across repeated boots.
/// </summary>
public class SerilogCorrelationTests : IDisposable
{
    [Fact]
    public async Task InvokeAsync_PushesIncomingCorrelationId_IntoLogContext()
    {
        using var captured = new CapturingLogger();
        var middleware = new CorrelationIdMiddleware(_ =>
        {
            captured.Logger.Information("ping");
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationIdMiddleware.CorrelationIdHeader] = "test-correlation-123";

        await middleware.InvokeAsync(context);

        captured.Events.Should().ContainSingle()
            .Which.Properties.Should().ContainKey("CorrelationId")
            .WhoseValue.Should().BeEquivalentTo(new ScalarValue("test-correlation-123"));
    }

    [Fact]
    public async Task InvokeAsync_GeneratesCorrelationId_WhenHeaderMissing()
    {
        using var captured = new CapturingLogger();
        var middleware = new CorrelationIdMiddleware(_ =>
        {
            captured.Logger.Information("ping");
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();

        await middleware.InvokeAsync(context);

        var responseId = context.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeader].ToString();
        responseId.Should().NotBeNullOrEmpty();
        captured.Events.Should().ContainSingle()
            .Which.Properties.Should().ContainKey("CorrelationId")
            .WhoseValue.Should().BeEquivalentTo(new ScalarValue(responseId));
    }

    [Theory]
    [InlineData("bad\r\ninjected")]
    [InlineData("   ")]
    [InlineData("has space")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task InvokeAsync_ReplacesInvalidIncomingCorrelationId_WithSafeGeneratedId(string invalidHeader)
    {
        using var captured = new CapturingLogger();
        var middleware = new CorrelationIdMiddleware(_ =>
        {
            captured.Logger.Information("ping");
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationIdMiddleware.CorrelationIdHeader] = invalidHeader;

        await middleware.InvokeAsync(context);

        var responseId = context.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeader].ToString();
        responseId.Should().NotBeNullOrEmpty();
        responseId.Should().NotBe(invalidHeader);
        responseId.Length.Should().BeLessThanOrEqualTo(CorrelationIdMiddleware.MaxCorrelationIdLength);
        context.TraceIdentifier.Should().Be(responseId);
        captured.Events.Should().ContainSingle()
            .Which.Properties.Should().ContainKey("CorrelationId")
            .WhoseValue.Should().BeEquivalentTo(new ScalarValue(responseId));
    }

    [Fact]
    public async Task CorrelationMiddleware_BeforeExceptionHandler_PreservesCorrelationIdInErrorLogContext()
    {
        using var captured = new CapturingLogger();
        using var loggerFactory = new Serilog.Extensions.Logging.SerilogLoggerFactory(captured.Logger);
        var handler = new GlobalExceptionHandler(
            loggerFactory.CreateLogger<GlobalExceptionHandler>(),
            Mock.Of<IHostEnvironment>(env => env.EnvironmentName == Environments.Production));

        using var diagnosticListener = new System.Diagnostics.DiagnosticListener("Microsoft.AspNetCore");
        var services = new ServiceCollection()
            .AddSingleton(diagnosticListener)
            .AddSingleton<System.Diagnostics.DiagnosticSource>(diagnosticListener)
            .AddSingleton<ILoggerFactory>(loggerFactory)
            .AddMetrics()
            .AddLogging()
            .AddProblemDetails()
            .AddSingleton<IExceptionHandler>(handler)
            .BuildServiceProvider();

        var app = new ApplicationBuilder(services);
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseExceptionHandler();
        app.Run(_ => throw new InvalidOperationException("boom"));

        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        context.Request.Headers[CorrelationIdMiddleware.CorrelationIdHeader] = "corr-exception-456";

        await app.Build().Invoke(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.Headers[CorrelationIdMiddleware.CorrelationIdHeader].ToString()
            .Should().Be("corr-exception-456");
        captured.Events.Should().Contain(e =>
            e.Level == LogEventLevel.Error &&
            e.Properties.ContainsKey("CorrelationId") &&
            Equals(e.Properties["CorrelationId"], new ScalarValue("corr-exception-456")));
    }

    [Fact]
    public async Task Boot_WithConsoleLogging_ServesTrafficAcrossRepeatedBoots()
    {
        for (var i = 0; i < 2; i++)
        {
            using var factory = new ApiBootFactory();
            using var client = factory.CreateClient();

            using var response = await client.GetAsync("/health/live");

            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Local Serilog logger (never touches the static <c>Log</c> class, so it
    /// cannot race factory boots that reconfigure it) piping to an in-memory
    /// sink. <c>FromLogContext</c> is what surfaces the middleware's
    /// <c>PushProperty</c>, exactly like the API's own configuration.
    /// </summary>
    private sealed class CapturingLogger : IDisposable
    {
        private readonly Logger _logger;
        private readonly CapturingSink _sink = new();

        public CapturingLogger()
        {
            _logger = new LoggerConfiguration()
                .Enrich.FromLogContext()
                .WriteTo.Sink(_sink)
                .CreateLogger();
        }

        public ILogger Logger => _logger;

        public IReadOnlyList<LogEvent> Events => _sink.Events;

        public void Dispose() => _logger.Dispose();
    }

    private sealed class CapturingSink : ILogEventSink
    {
        private readonly List<LogEvent> _events = new();

        public IReadOnlyList<LogEvent> Events
        {
            get
            {
                lock (_events)
                {
                    return _events.ToList();
                }
            }
        }

        public void Emit(LogEvent logEvent)
        {
            lock (_events)
            {
                _events.Add(logEvent);
            }
        }
    }
}

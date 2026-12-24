using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
using Serilog.Core;
using Serilog.Events;
using Serilog;
using TutorHub.Api.Exceptions;
using TutorHub.Api.Logging;
using TutorHub.Application.Options;

namespace TutorHub.Api.IntegrationTests;

public class ConsoleLoggingTests
{
    [Theory]
    [InlineData(200, true, 2000, LogEventLevel.Debug)]
    [InlineData(404, true, 20, LogEventLevel.Error)]
    [InlineData(404, false, 20, LogEventLevel.Information)]
    [InlineData(409, false, 20, LogEventLevel.Information)]
    [InlineData(401, false, 20, LogEventLevel.Warning)]
    [InlineData(403, false, 20, LogEventLevel.Warning)]
    [InlineData(429, false, 20, LogEventLevel.Warning)]
    [InlineData(200, false, 101, LogEventLevel.Warning)]
    [InlineData(500, false, 1, LogEventLevel.Error)]
    public void RequestSeverity(int status, bool health, double elapsed, LogEventLevel expected)
    {
        Assert.Equal(expected, RequestLoggingExtensions.LevelFor(status, health, elapsed, 100, null));
        Assert.Equal(LogEventLevel.Error, RequestLoggingExtensions.LevelFor(status, health, elapsed, 100, new Exception()));
    }

    [Theory]
    [InlineData("Text")]
    [InlineData("Json")]
    public void SingleLinePreservesContextWithoutSecrets(string format)
    {
        var log = Capture("TutorHub.Infrastructure.BackgroundJobs.AutoPayoutJob",
            new PostgresException("column s.PayoutBlockedReason does not exist", "ERROR", "ERROR", "42703",
                detail: "sensitive-detail"));
        var output = Format(log, format);
        Assert.Single(output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain("sensitive", output);
        Assert.DoesNotContain("\u001b", output, StringComparison.Ordinal);
        Assert.Contains("DB_UNDEFINED_COLUMN", output);
        Assert.Contains("s.PayoutBlockedReason", output);
        Assert.Contains("trace-123", output);
        if (format == "Json")
        {
            using var document = JsonDocument.Parse(output);
            Assert.Equal("JOB", document.RootElement.GetProperty("Category").GetString());
            Assert.Equal("42703", document.RootElement.GetProperty("SqlState").GetString());
        }
        else Assert.Contains("[ERR] [JOB] [AutoPayoutJob]", output);
    }

    [Theory]
    [InlineData("Text", "SMTP")]
    [InlineData("Json", "SignalR")]
    public void DeliveryFailuresKeepIdentifiersAndHidePrivateFields(string format, string channel)
    {
        var sink = new CaptureSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var id = Guid.NewGuid();
        logger.Warning(new InvalidOperationException("private exception"),
            "{Channel} failed for notification {NotificationId} ({ErrorType}) {Email} {Otp} {Body}",
            channel, id, "TimeoutException", "private@example.org", "private-otp", "private body");

        var output = Format(sink.Event!, format);
        Assert.Contains(channel, output);
        Assert.Contains(id.ToString(), output);
        Assert.Contains("TimeoutException", output);
        Assert.DoesNotContain("private", output);
    }

    [Theory]
    [InlineData("Text")]
    [InlineData("Json")]
    public void PaymentWebhookActivationFailurePreservesReconciliationIdentifiersWithoutSecrets(string format)
    {
        var sink = new CaptureSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        var bookingId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        logger.ForContext("SourceContext", "TutorHub.Application.Features.Payments.HandlePaymentWebhook.HandlePaymentWebhookCommandHandler")
            .ForContext("CorrelationId", "trace-ipn-999")
            .Error(
                new InvalidOperationException("sensitive-internal-detail"),
                "Payment webhook {Outcome} | Activation failed after gateway capture; rolled back for reconciliation | ErrorCode={ErrorCode} BookingId={BookingId} TransactionId={TransactionId} MerchantReference={MerchantReference} ProviderTransactionId={ProviderTransactionId} {Signature} {Email}",
                "ManualReviewRequired",
                "TUTOR_WALLET_OWNERSHIP_MISMATCH",
                bookingId,
                transactionId,
                "THB261222100000ABC123",
                "550001",
                "secret-hmac-signature",
                "student@example.org");

        var output = Format(sink.Event!, format);
        Assert.Contains("ManualReviewRequired", output);
        Assert.Contains("TUTOR_WALLET_OWNERSHIP_MISMATCH", output);
        Assert.Contains(bookingId.ToString(), output);
        Assert.Contains(transactionId.ToString(), output);
        Assert.Contains("THB261222100000ABC123", output);
        Assert.Contains("550001", output);
        Assert.Contains("trace-ipn-999", output);
        Assert.DoesNotContain("secret-hmac-signature", output);
        Assert.DoesNotContain("student@example.org", output);
        Assert.DoesNotContain("sensitive-internal-detail", output);
    }

    [Fact]
    public void StartupValidationShowsKeysOnly()
    {
        var error = new OptionsValidationException("", typeof(EmailOptions),
            ["DataAnnotation validation failed for 'EmailOptions' members: 'SiteUrl' sensitive-value"]);
        var output = Format(Capture("Startup", new AggregateException(error)), "Text");
        Assert.Contains("Email__SiteUrl", output);
        Assert.DoesNotContain("sensitive", output);
    }

    [Fact]
    public void DatabaseDuplicatesAreScopedToOneWorker()
    {
        var filter = new WorkerDatabaseLogFilter(TimeProvider.System);
        var error = new PostgresException("missing", "ERROR", "ERROR", "42703");
        var log = Capture("Microsoft.EntityFrameworkCore.Database.Command", error);
        Assert.False(filter.IsRepeated(log));
        log.AddPropertyIfAbsent(new LogEventProperty("JobName", new ScalarValue("Worker")));
        Assert.False(filter.IsRepeated(log));
        Assert.True(filter.IsRepeated(log));
        log.AddOrUpdateProperty(new LogEventProperty("JobName", new ScalarValue("Other")));
        Assert.False(filter.IsRepeated(log));
    }

    [Fact]
    public void RepeatedCommandErrorsWithoutExceptionsAreThrottledByStatement()
    {
        var filter = new WorkerDatabaseLogFilter(TimeProvider.System);
        var sink = new CaptureSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink)
            .Enrich.WithProperty("JobName", "Worker")
            .Enrich.WithProperty("SourceContext", "Microsoft.EntityFrameworkCore.Database.Command")
            .CreateLogger();
        logger.Error("Failed executing {commandText}", "SELECT sensitive");
        Assert.False(filter.IsRepeated(sink.Event!));
        Assert.True(filter.IsRepeated(sink.Event!));
        Assert.DoesNotContain("sensitive", Format(sink.Event!, "Json"));
        logger.Error("Failed executing {commandText}", "SELECT different");
        Assert.False(filter.IsRepeated(sink.Event!));
    }

    private static string Format(LogEvent log, string format)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Logging:ConsoleFormat"] = format }).Build();
        using var writer = new StringWriter();
        new ConsoleLogFormatter(config, false).Format(log, writer);
        return writer.ToString();
    }

    private static LogEvent Capture(string source, Exception error)
    {
        var sink = new CaptureSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        logger.ForContext("SourceContext", source).ForContext("CorrelationId", "trace-123")
            .ForContext("RequestPath", "/path?access_token=sensitive-token")
            .Error(error, "Failed {Email} {Body}", "sensitive@example.org", "sensitive\nbody");
        return sink.Event!;
    }

    private sealed class CaptureSink : ILogEventSink
    {
        public LogEvent? Event { get; private set; }
        public void Emit(LogEvent logEvent) => Event = logEvent;
    }
}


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

        public Serilog.ILogger Logger => _logger;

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

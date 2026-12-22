using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Parsing;

namespace TutorHub.Api.Logging;

internal sealed class ConsoleLogFormatter(IConfiguration configuration, bool development) : ITextFormatter
{
    private readonly bool _json = string.Equals(configuration["Logging:ConsoleFormat"], "Json",
        StringComparison.OrdinalIgnoreCase);
    private readonly bool _stack = bool.TryParse(configuration["Logging:IncludeStackTrace"], out var enabled)
        ? enabled : development;

    public void Format(LogEvent log, TextWriter output)
    {
        var source = log.Properties.GetValueOrDefault("SourceContext") is ScalarValue { Value: string name }
            ? name : "Startup";
        var component = source[(source.LastIndexOf('.') + 1)..];
        var fields = new Dictionary<string, object?>();
        foreach (var (key, property) in log.Properties)
        {
            if (property is ScalarValue { Value: { } value } && Safe(key, value))
                fields[key] = value is Enum ? value.ToString() : value;
        }

        // Never render arbitrary exception messages, provider SQL, request paths or untrusted scope data.
        var message = Message(log, source, fields);
        if (log.Exception is { } error)
            Describe(error, fields);

        var category = fields.GetValueOrDefault("Dependency") switch
        {
            "redis" => "REDIS",
            "database" => "DB",
            _ when fields.ContainsKey("NextMigration") => "DB",
            _ when source.Contains("RequestLoggingMiddleware") || source.Contains("GlobalExceptionHandler") => "HTTP",
            _ when source.EndsWith("Job", StringComparison.Ordinal) || source.Contains("BackgroundJobs") => "JOB",
            _ when source.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                || source.StartsWith("Npgsql", StringComparison.Ordinal) || source.Contains(".Persistence.") => "DB",
            _ when source.Contains(".Redis.") => "REDIS",
            _ => "APP"
        };

        var timestamp = log.Timestamp.UtcDateTime;
        if (_json)
        {
            if (log.TraceId is { } traceId) fields["@tr"] = traceId.ToString();
            if (log.SpanId is { } spanId) fields["@sp"] = spanId.ToString();
            fields["@t"] = timestamp;
            fields["@l"] = log.Level.ToString();
            fields["@m"] = message;
            fields["Category"] = category;
            fields["Component"] = component;
            fields["SourceContext"] = source;
            output.WriteLine(JsonSerializer.Serialize(fields));
            return;
        }

        var level = log.Level switch
        {
            LogEventLevel.Verbose => "VRB",
            LogEventLevel.Debug => "DBG",
            LogEventLevel.Information => "INF",
            LogEventLevel.Warning => "WRN",
            LogEventLevel.Error => "ERR",
            _ => "FTL"
        };
        var renderedKeys = log.MessageTemplate.Tokens.OfType<PropertyToken>().Select(t => t.PropertyName).ToHashSet();
        var context = fields
            .Where(p => p.Key is not ("Application" or "EnvironmentName") && p.Value as string != component)
            .Where(p => !renderedKeys.Contains(p.Key))
            .Select(p => $"{p.Key}={p.Value}");
        var suffix = string.Join(" ", context);
        output.WriteLine($"[{timestamp:yyyy-MM-dd HH:mm:ss.fff}Z] [{level}] [{category}] [{component}] {message}" +
            (suffix.Length == 0 ? "" : " | " + suffix));
    }

    private static bool Safe(string key, object value)
    {
        if (value is Enum) return key is "Status" or "BookingStatus" or "Error";
        if (value is Guid) return key.EndsWith("Id", StringComparison.Ordinal);
        if (value is not string text)
            return (value is bool or int or long or double or decimal) &&
                key is "Count" or "StatusCode" or "Elapsed" or "ElapsedMs" or "DurationMs" or "Processed"
                    or "Failures" or "RetrySeconds" or "Applied" or "Pending" or "AutoMigration"
                    or "Success" or "BodyLength" or "Attempt" or "MaxAttempts" or "DurationSeconds";

        if (text.Length > 200 || text.Any(char.IsControl)) return false;
        return key switch
        {
            "Channel" => text is "SignalR" or "SMTP",
            "Outcome" => text is "Initiated" or "Succeeded" or "Failed" or "Pending"
                or "DuplicateIgnored" or "ManualReviewRequired" or "Recovered",
            "Endpoint" => text == "(unmatched)" || text.StartsWith('/') && !text.Contains('?'),
            "MerchantReference" or "ProviderTransactionId" or "ErrorCode" =>
                text.Length <= 64 && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'),
            "CorrelationId" or "RequestMethod" or "JobName" or "EnvironmentName" or "Runtime"
                or "Application" or "ErrorType" or "ExceptionType" or "Dependency" or "HealthStatus" or "NextMigration"
                or "UseCase" or "EventType" or "RequestName" or "WorkerId" =>
                text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '+'),
            _ => key.EndsWith("Id", StringComparison.Ordinal) && Guid.TryParse(text, out _)
        };
    }

    private static string Message(LogEvent log, string source, Dictionary<string, object?> fields)
    {
        if (source.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal))
            return $"EF Core {source.Split('.').Last()} {log.Level}";
        if (source.StartsWith("Npgsql", StringComparison.Ordinal)) return $"PostgreSQL {log.Level}";

        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        foreach (var token in log.MessageTemplate.Tokens)
        {
            if (token is not PropertyToken property)
                writer.Write(token);
            else if (!fields.TryGetValue(property.PropertyName, out var value))
                writer.Write("[redacted]");
            else
                writer.Write(value is IFormattable formatted
                    ? formatted.ToString(property.Format, CultureInfo.InvariantCulture) : value);
        }
        return writer.ToString().ReplaceLineEndings(" ");
    }

    private void Describe(Exception error, Dictionary<string, object?> fields)
    {
        var errors = error is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions.AsEnumerable() : [error];
        var validation = errors.OfType<OptionsValidationException>()
            .SelectMany(e => e.Failures.Select(f =>
            {
                // Only show member names from the validated type, never option values.
                var section = e.OptionsType.Name.Replace("Options", "");
                var member = e.OptionsType.GetProperties().FirstOrDefault(p => f.Contains($"'{p.Name}'"));
                return member == null ? section : $"{section}__{member.Name}";
            })).Distinct().ToArray();
        if (validation.Length > 0) fields["InvalidConfiguration"] = string.Join(",", validation);

        var root = errors.FirstOrDefault()?.GetBaseException() ?? error;
        fields["ExceptionType"] = root.GetType().Name;
        if (root is DbException { SqlState: { } sql })
        {
            fields["SqlState"] = sql;
            fields["ErrorCode"] = sql switch
            {
                "42703" => "DB_UNDEFINED_COLUMN",
                "42P01" => "DB_UNDEFINED_TABLE",
                "23505" => "DB_UNIQUE_VIOLATION",
                "23503" => "DB_FOREIGN_KEY_VIOLATION",
                "40P01" => "DB_DEADLOCK",
                _ => "DB_ERROR"
            };
            if (sql == "42703" && root is Npgsql.PostgresException pg)
            {
                var match = System.Text.RegularExpressions.Regex.Match(pg.MessageText,
                    @"^column ([A-Za-z0-9_.]+) does not exist$");
                if (match.Success) fields["Column"] = match.Groups[1].Value;
            }
        }

        if (_stack || !fields.ContainsKey("InvalidConfiguration"))
            AddFrames(root, fields);
    }

    private void AddFrames(Exception root, Dictionary<string, object?> fields)
    {
        var frames = new StackTrace(root, true).GetFrames()
            .Where(f => f.GetMethod()?.DeclaringType?.Namespace?.StartsWith("TutorHub.", StringComparison.Ordinal) == true);
        var trace = frames.Take(_stack ? 32 : 1).Select(frame =>
        {
            var method = frame.GetMethod()!;
            var type = method.DeclaringType!;
            var end = type.Name.IndexOf('>');
            var operation = method.Name == "MoveNext" && type.Name.StartsWith('<') && end > 1
                ? $"{type.DeclaringType?.Name}.{type.Name[1..end]}"
                : $"{type.Name}.{method.Name}";
            return $"{operation}:{frame.GetFileLineNumber()}";
        });
        var location = string.Join(" <- ", trace);
        if (location.Length > 0) fields[_stack ? "StackTrace" : "Location"] = location;
    }
}

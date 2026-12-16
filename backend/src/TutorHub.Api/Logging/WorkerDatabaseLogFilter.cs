using System.Data.Common;
using Serilog.Events;

namespace TutorHub.Api.Logging;

// EF emits the same failure for the command and again while enumerating the query.
// Keep the first diagnostic per worker and the worker's own failure/recovery summaries.
internal sealed class WorkerDatabaseLogFilter(TimeProvider clock)
{
    private readonly Dictionary<(string Job, bool Command), (string Signature, long At)> _last = new();

    internal bool IsRepeated(LogEvent log)
    {
        if (!log.Properties.TryGetValue("JobName", out var name) ||
            name is not ScalarValue { Value: string job } ||
            !log.Properties.TryGetValue("SourceContext", out var context) ||
            context is not ScalarValue { Value: string source }) return false;

        if (log.MessageTemplate.Text.StartsWith("Batch completed", StringComparison.Ordinal) ||
            log.MessageTemplate.Text.StartsWith("Worker loop recovered", StringComparison.Ordinal))
        {
            lock (_last)
            {
                _last.Remove((job, true));
                _last.Remove((job, false));
            }
            return false;
        }

        if (!source.StartsWith("Microsoft.EntityFrameworkCore.", StringComparison.Ordinal)) return false;

        // CommandError may carry only a command template and no exception.
        // Fingerprint the statement in memory without retaining or printing SQL.
        var command = log.Exception is null && log.Level == LogEventLevel.Error &&
            source == "Microsoft.EntityFrameworkCore.Database.Command";
        string signature;
        if (command && log.Properties.TryGetValue("commandText", out var sql)
            && sql is ScalarValue { Value: string statement })
            signature = statement.GetHashCode(StringComparison.Ordinal).ToString();
        else if (log.Exception?.GetBaseException() is DbException { SqlState: { } state } db)
            signature = $"{state}:{db.Message.GetHashCode(StringComparison.Ordinal)}";
        else return false;

        var now = clock.GetTimestamp();
        lock (_last)
        {
            if (_last.TryGetValue((job, command), out var previous) && previous.Signature == signature &&
                clock.GetElapsedTime(previous.At, now) < TimeSpan.FromMinutes(5)) return true;
            _last[(job, command)] = (signature, now);
            return false;
        }
    }
}

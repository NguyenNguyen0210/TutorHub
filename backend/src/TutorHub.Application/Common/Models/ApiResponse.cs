namespace TutorHub.Application.Common.Models;

public class ApiResponse<T>
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; set; }
    public bool Success { get; set; }
    public string Message { get; set; } = default!;
    public T? Data { get; set; }
    public List<string>? Errors { get; set; }
    public string? TraceId { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    public static ApiResponse<T> SuccessResult(T data, string? message = "Operation completed successfully.") =>
        new()
        {
            Success = true,
            Data = data,
            Message = string.IsNullOrWhiteSpace(message) ? "Operation completed successfully." : message
        };

    public static ApiResponse<T> FailureResult(
        string message,
        List<string>? errors = null,
        string? traceId = null,
        string? code = null) =>
        new()
        {
            Success = false,
            Message = message,
            Errors = errors,
            Code = code,
            TraceId = traceId
        };

    public static ApiResponse<T> FailureResult(
        string message,
        string error,
        string? traceId = null) =>
        new()
        {
            Success = false,
            Message = message,
            Errors = new List<string> { error },
            TraceId = traceId
        };
}

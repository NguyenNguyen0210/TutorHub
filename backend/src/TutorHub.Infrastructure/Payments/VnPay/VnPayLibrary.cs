using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace TutorHub.Infrastructure.Payments.VnPay;

public class VnPayLibrary
{
    private readonly SortedList<string, string> _requestData = new(StringComparer.Ordinal);
    private readonly SortedList<string, string> _responseData = new(StringComparer.Ordinal);

    public void AddRequestData(string key, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            _requestData[key] = value;
        }
    }

    public void AddResponseData(string key, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            _responseData[key] = value;
        }
    }

    public string CreateRequestUrl(string baseUrl, string vnpHashSecret)
    {
        var queryString = BuildQueryString(_requestData);
        var secureHash = ComputeHmacSha512Hex(vnpHashSecret, queryString);
        return $"{baseUrl}?{queryString}&vnp_SecureHash={secureHash}";
    }

    public bool ValidateSignature(string inputHash, string secretKey)
    {
        if (!TryDecodeHex(inputHash, out var providedBytes))
        {
            return false;
        }

        var expectedBytes = ComputeHmacSha512Bytes(secretKey, BuildQueryString(_responseData));
        return providedBytes.Length == expectedBytes.Length
               && CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    /// <summary>
    /// Builds the response checksum for the accumulated vnp_* response data — the exact
    /// counterpart of <see cref="ValidateSignature"/>, reused by the development simulator.
    /// </summary>
    public string CreateResponseSignature(string secretKey)
        => ComputeHmacSha512Hex(secretKey, BuildQueryString(_responseData));

    /// <summary>
    /// Formats a major-unit VND amount into VNPay's integer minor-unit string (amount * 100, no decimals).
    /// </summary>
    public static string FormatMinorUnits(decimal amount)
        => ((long)Math.Round(amount * 100m, 0, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);

    private static string BuildQueryString(SortedList<string, string> data)
    {
        var sb = new StringBuilder();
        foreach (var (key, value) in data)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('&');
            }

            sb.Append(WebUtility.UrlEncode(key));
            sb.Append('=');
            sb.Append(WebUtility.UrlEncode(value));
        }

        return sb.ToString();
    }

    private static byte[] ComputeHmacSha512Bytes(string key, string inputData)
        => HMACSHA512.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(inputData));

    private static string ComputeHmacSha512Hex(string key, string inputData)
        => Convert.ToHexString(ComputeHmacSha512Bytes(key, inputData)).ToLowerInvariant();

    private static bool TryDecodeHex(string? hex, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(hex) || (hex.Length & 1) != 0)
        {
            return false;
        }

        try
        {
            bytes = Convert.FromHexString(hex);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

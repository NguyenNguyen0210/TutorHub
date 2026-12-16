using System.Text;
using FileSignatures;
using FileSignatures.Formats;
using TutorHub.Application.Common.Files;

namespace TutorHub.Application.Common.Security;

/// <summary>
/// Validates uploaded file headers using the <c>FileSignatures</c> library
/// (<see cref="IFileFormatInspector"/>), supplemented with ISO BMFF MP4 brand
/// variants and basic UTF-8 text validation for <c>.txt</c> attachments.
/// </summary>
public static class FileSignatureValidator
{
    /// <summary>
    /// Additional ISO Base Media brands accepted as MP4 beyond the three built into
    /// <c>FileSignatures</c> (<c>mp42</c>, <c>isom</c>, <c>M4V </c>).
    /// QuickTime (<c>qt  </c>) is deliberately excluded because browsers cannot reliably play it inline.
    /// </summary>
    private static readonly string[] AdditionalMp4Brands =
    [
        "iso2", "iso3", "iso4", "iso5", "iso6", "mp41",
        "avc1", "M4VH", "dash", "mmp4", "f4v ", "MSNV"
    ];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly IFileFormatInspector DefaultInspector = CreateInspector();

    public static IFileFormatInspector CreateInspector()
    {
        var formats = FileFormatLocator.GetFormats()
            .Concat(AdditionalMp4Brands.Select(brand => new AdditionalMp4BrandFormat(brand)))
            .ToList();

        return new FileFormatInspector(formats);
    }

    public static bool IsValidSignature(Stream? stream, string extension, out string detectedMime)
        => IsValidSignature(stream, extension, DefaultInspector, out detectedMime);

    public static bool IsValidSignature(
        Stream? stream,
        string extension,
        IFileFormatInspector inspector,
        out string detectedMime)
    {
        detectedMime = "application/octet-stream";

        if (stream is null || !stream.CanRead || string.IsNullOrWhiteSpace(extension))
        {
            return false;
        }

        var ext = extension.Trim().ToLowerInvariant().TrimStart('.');
        if (string.IsNullOrEmpty(ext))
        {
            return false;
        }

        var (header, bytesRead, reachedEndOfStream) = ReadHeaderPrefix(stream);
        if (bytesRead == 0)
        {
            return false;
        }

        using var headerStream = new MemoryStream(header, 0, bytesRead, writable: false);
        var detectedFormat = inspector.DetermineFileFormat(headerStream);

        if (ext is "txt")
        {
            // Reject disguised binaries recognized by FileSignatures (e.g. MZ/EXE, ELF, PDF, ZIP, images)
            // as well as NUL bytes or invalid UTF-8 sequences.
            if (detectedFormat is not null || !IsLikelyPlainText(header.AsSpan(0, bytesRead), reachedEndOfStream))
            {
                return false;
            }

            detectedMime = "text/plain";
            return true;
        }

        if (detectedFormat is null)
        {
            return false;
        }

        return detectedFormat.MediaType.ToLowerInvariant() switch
        {
            "image/jpeg" when ext is "jpg" or "jpeg" => SetMime("image/jpeg", out detectedMime),
            "image/png" when ext is "png" => SetMime("image/png", out detectedMime),
            "application/pdf" when ext is "pdf" => SetMime("application/pdf", out detectedMime),
            "image/webp" when ext is "webp" && HasRiffContainer(header.AsSpan(0, bytesRead)) => SetMime("image/webp", out detectedMime),
            "image/gif" when ext is "gif" => SetMime("image/gif", out detectedMime),
            "video/mp4" when ext is "mp4" => SetMime("video/mp4", out detectedMime),
            _ => false
        };
    }

    private static (byte[] Buffer, int BytesRead, bool ReachedEndOfStream) ReadHeaderPrefix(Stream stream)
    {
        var buffer = new byte[UploadLimits.HeaderInspectionBytes];
        long initialPosition = 0;
        var canSeek = stream.CanSeek;

        if (canSeek)
        {
            initialPosition = stream.Position;
            stream.Position = 0;
        }

        try
        {
            // ReadAtLeast loops until the requested prefix is filled or EOF is reached,
            // avoiding partial-read bugs from a single Stream.Read() call.
            var bytesRead = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            var reachedEndOfStream = bytesRead < buffer.Length
                || (canSeek && stream.Length <= bytesRead);
            return (buffer, bytesRead, reachedEndOfStream);
        }
        finally
        {
            if (canSeek)
            {
                stream.Position = initialPosition;
            }
        }
    }

    private static bool HasRiffContainer(ReadOnlySpan<byte> header)
        => header.Length >= 12
           && header[0] == (byte)'R'
           && header[1] == (byte)'I'
           && header[2] == (byte)'F'
           && header[3] == (byte)'F';

    private static bool IsLikelyPlainText(ReadOnlySpan<byte> sample, bool reachedEndOfStream)
    {
        if (sample.IsEmpty)
        {
            return false;
        }

        // Disallow NUL and non-whitespace control characters common in binary payloads.
        foreach (var b in sample)
        {
            if (b == 0x00 || (b < 0x09) || (b is > 0x0D and < 0x20))
            {
                return false;
            }
        }

        // If the stream was truncated right at the prefix boundary, trim up to 3 trailing
        // UTF-8 continuation/leading bytes so a valid multi-byte character split at byte 4096 passes.
        var toValidate = reachedEndOfStream ? sample : TrimIncompleteTrailingUtf8(sample);
        if (toValidate.IsEmpty)
        {
            return false;
        }

        try
        {
            StrictUtf8.GetCharCount(toValidate);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static ReadOnlySpan<byte> TrimIncompleteTrailingUtf8(ReadOnlySpan<byte> sample)
    {
        var end = sample.Length;
        var continuationCount = 0;

        while (end > 0 && continuationCount < 3 && (sample[end - 1] & 0b1100_0000) == 0b1000_0000)
        {
            end--;
            continuationCount++;
        }

        if (end > 0 && sample[end - 1] >= 0b1100_0000)
        {
            var lead = sample[end - 1];
            var expectedLength = lead switch
            {
                >= 0b1111_0000 => 4,
                >= 0b1110_0000 => 3,
                _ => 2
            };

            if (1 + continuationCount < expectedLength)
            {
                return sample[..(end - 1)];
            }
        }

        return sample;
    }

    private static bool SetMime(string mime, out string detectedMime)
    {
        detectedMime = mime;
        return true;
    }

    private sealed class AdditionalMp4BrandFormat : FileFormat
    {
        public AdditionalMp4BrandFormat(string brand)
            : base(Encoding.ASCII.GetBytes("ftyp" + brand), "video/mp4", "mp4", offset: 4)
        {
        }
    }
}

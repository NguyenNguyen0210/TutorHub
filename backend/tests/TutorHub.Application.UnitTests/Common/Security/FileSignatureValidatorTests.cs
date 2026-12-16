using System.Text;
using FluentAssertions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Common.Security;
using Xunit;

namespace TutorHub.Application.UnitTests.Common.Security;

public class FileSignatureValidatorTests
{
    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];
    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
    private static readonly byte[] PdfBytes = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37, 0x0A, 0x25, 0xE2, 0xE3];
    private static readonly byte[] WebpBytes = [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];
    private static readonly byte[] GifBytes = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00];
    private static readonly byte[] ExeBytes = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00];

    [Fact]
    public void IsValidSignature_JpegSignature_ShouldReturnTrueAndMime()
    {
        using var stream = new MemoryStream(JpegBytes);
        FileSignatureValidator.IsValidSignature(stream, ".jpg", out var detectedMime).Should().BeTrue();
        detectedMime.Should().Be("image/jpeg");
    }

    [Fact]
    public void IsValidSignature_PngSignature_ShouldReturnTrueAndMime()
    {
        using var stream = new MemoryStream(PngBytes);
        FileSignatureValidator.IsValidSignature(stream, ".png", out var detectedMime).Should().BeTrue();
        detectedMime.Should().Be("image/png");
    }

    [Fact]
    public void IsValidSignature_PdfWebpAndGif_ShouldReturnExpectedMimes()
    {
        using var pdf = new MemoryStream(PdfBytes);
        FileSignatureValidator.IsValidSignature(pdf, ".pdf", out var pdfMime).Should().BeTrue();
        pdfMime.Should().Be("application/pdf");

        using var webp = new MemoryStream(WebpBytes);
        FileSignatureValidator.IsValidSignature(webp, ".webp", out var webpMime).Should().BeTrue();
        webpMime.Should().Be("image/webp");

        using var gif = new MemoryStream(GifBytes);
        FileSignatureValidator.IsValidSignature(gif, ".gif", out var gifMime).Should().BeTrue();
        gifMime.Should().Be("image/gif");
    }

    [Theory]
    [InlineData("mp42")]
    [InlineData("isom")]
    [InlineData("iso2")]
    [InlineData("avc1")]
    [InlineData("M4V ")]
    [InlineData("dash")]
    public void IsValidSignature_SupportedMp4Brands_ShouldReturnVideoMp4(string brand)
    {
        var bytes = new byte[16];
        bytes[3] = 0x18;
        Encoding.ASCII.GetBytes("ftyp" + brand).CopyTo(bytes, 4);
        using var stream = new MemoryStream(bytes);

        FileSignatureValidator.IsValidSignature(stream, ".mp4", out var detectedMime).Should().BeTrue();
        detectedMime.Should().Be("video/mp4");
    }

    [Fact]
    public void IsValidSignature_QuickTimeAsMp4_ShouldBeRejected()
    {
        var qtBytes = new byte[] { 0x00, 0x00, 0x00, 0x14, 0x66, 0x74, 0x79, 0x70, 0x71, 0x74, 0x20, 0x20 };
        using var stream = new MemoryStream(qtBytes);

        FileSignatureValidator.IsValidSignature(stream, ".mp4", out _).Should().BeFalse();
    }

    [Fact]
    public void IsValidSignature_SpoofedWebpWithoutRiffHeader_ShouldBeRejected()
    {
        var fakeWebp = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50 };
        using var stream = new MemoryStream(fakeWebp);

        FileSignatureValidator.IsValidSignature(stream, ".webp", out _).Should().BeFalse();
    }

    [Fact]
    public void IsValidSignature_InvalidHeaderAndExtensionMismatch_ShouldReturnFalse()
    {
        using var exeAsJpg = new MemoryStream(ExeBytes);
        FileSignatureValidator.IsValidSignature(exeAsJpg, ".jpg", out var detectedMime).Should().BeFalse();
        detectedMime.Should().Be("application/octet-stream");

        using var pngAsJpg = new MemoryStream(PngBytes);
        FileSignatureValidator.IsValidSignature(pngAsJpg, ".jpg", out _).Should().BeFalse();
    }

    [Fact]
    public void IsValidSignature_PlainText_AcceptsValidUtf8AndRejectsDisguisedBinaries()
    {
        var vietnameseText = Encoding.UTF8.GetBytes("Xin chào TutorHub — tài liệu bài tập Toán 10.\r\nDòng 2.");
        using var validTxt = new MemoryStream(vietnameseText);
        FileSignatureValidator.IsValidSignature(validTxt, ".txt", out var txtMime).Should().BeTrue();
        txtMime.Should().Be("text/plain");

        // Multi-byte UTF-8 character straddling the 4096-byte inspection boundary must still pass.
        var longText = new string('a', UploadLimits.HeaderInspectionBytes - 1) + "ệ" + " tail";
        using var boundaryTxt = new MemoryStream(Encoding.UTF8.GetBytes(longText));
        FileSignatureValidator.IsValidSignature(boundaryTxt, ".txt", out _).Should().BeTrue();

        using var exeAsTxt = new MemoryStream(ExeBytes);
        FileSignatureValidator.IsValidSignature(exeAsTxt, ".txt", out _).Should().BeFalse();

        using var pdfAsTxt = new MemoryStream(PdfBytes);
        FileSignatureValidator.IsValidSignature(pdfAsTxt, ".txt", out _).Should().BeFalse();

        using var nulAsTxt = new MemoryStream("hello\0world"u8.ToArray());
        FileSignatureValidator.IsValidSignature(nulAsTxt, ".txt", out _).Should().BeFalse();

        using var invalidUtf8 = new MemoryStream([0xC3, 0x28, 0xA0, 0xA1]);
        FileSignatureValidator.IsValidSignature(invalidUtf8, ".txt", out _).Should().BeFalse();
    }

    [Fact]
    public void IsValidSignature_RestoresSeekableStreamPosition()
    {
        using var stream = new MemoryStream(PngBytes);
        stream.Position = 5;

        FileSignatureValidator.IsValidSignature(stream, ".png", out var mime).Should().BeTrue();
        mime.Should().Be("image/png");
        stream.Position.Should().Be(5);
    }

    [Fact]
    public void IsValidSignature_HandlesNonSeekableAndPartialReadStreamsSafely()
    {
        using var chunkedNonSeekable = new PartialReadNonSeekableStream(WebpBytes, maxBytesPerRead: 2);

        FileSignatureValidator.IsValidSignature(chunkedNonSeekable, ".webp", out var mime).Should().BeTrue();
        mime.Should().Be("image/webp");
    }

    private sealed class PartialReadNonSeekableStream(byte[] data, int maxBytesPerRead) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException("Non-seekable stream does not support Length.");
        public override long Position
        {
            get => throw new NotSupportedException("Non-seekable stream does not support Position.");
            set => throw new NotSupportedException("Non-seekable stream does not support Position.");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = data.Length - _offset;
            if (remaining <= 0) return 0;

            var toCopy = Math.Min(Math.Min(count, maxBytesPerRead), remaining);
            Buffer.BlockCopy(data, _offset, buffer, offset, toCopy);
            _offset += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

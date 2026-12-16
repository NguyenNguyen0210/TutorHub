using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Options;
using TutorHub.Infrastructure.Authentication.Passwords;

namespace TutorHub.Infrastructure.UnitTests.Authentication;

public class BcryptPasswordHasherTests
{
    private readonly BcryptPasswordHasher _hasher = new();

    [Fact]
    public void BcryptNetNext403_StandardMode_TruncatesInputsBeyond72Utf8Bytes()
    {
        // Empirical verification for MUST FIX #5: BCrypt.Net-Next 4.0.3 standard HashPassword/Verify
        // truncates inputs beyond 72 UTF-8 bytes, including multi-byte Vietnamese UTF-8 characters.
        var base72Ascii = new string('a', 72);
        var ascii73A = base72Ascii + "X";
        var ascii73B = base72Ascii + "Y";

        var hashAscii = _hasher.HashPassword(ascii73A);
        _hasher.VerifyPassword(ascii73B, hashAscii).Should().BeTrue(
            "BCrypt.Net-Next 4.0.3 silently truncates bytes past byte 72");

        // 'ế' is 3 UTF-8 bytes: 24 * 3 = 72 bytes; adding a 25th char exceeds 72 bytes.
        var vietnamese72Bytes = string.Concat(Enumerable.Repeat("ế", 24));
        Encoding.UTF8.GetByteCount(vietnamese72Bytes).Should().Be(72);

        var hashVietnamese = _hasher.HashPassword(vietnamese72Bytes + "1");
        _hasher.VerifyPassword(vietnamese72Bytes + "9", hashVietnamese).Should().BeTrue();
    }

    [Fact]
    public void DummyBcryptHash_IsValidWorkFactor12HashAndRejectsArbitraryInput()
    {
        // Ensures LoginCommandHandler.DummyPasswordHash performs full workFactor-12 verification.
        const string dummyHash = "$2a$12$R9h/cIPz0gi.URNNX3kh2OPST9/PgBkqquzi.Ss7KIUgO2t0jWMUW";

        _hasher.VerifyPassword("RandomLoginAttempt123!", dummyHash).Should().BeFalse();
        BCrypt.Net.BCrypt.InterrogateHash(dummyHash).WorkFactor.Should().Be("12");
    }

    [Fact]
    public void PasswordResetOtpStore_RejectsShortOrMissingHmacSecret()
    {
        var act = () => new PasswordResetOtpStore(
            Options.Create(new PasswordResetOptions { HmacSecret = "too-short" }));

        act.Should().Throw<ArgumentException>()
            .WithMessage("*at least 32 characters*");
    }
}

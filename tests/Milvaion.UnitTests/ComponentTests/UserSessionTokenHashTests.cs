using FluentAssertions;
using Milvaion.Domain;

namespace Milvaion.UnitTests.ComponentTests;

/// <summary>
/// Session tokens are stored as SHA-256 hashes. The format must match the SQL of the HashSessionTokens migration:
/// encode(sha256(convert_to(token, 'UTF8')), 'hex').
/// </summary>
[Trait("Component Unit Tests", "Session token hashing.")]
public class UserSessionTokenHashTests
{
    [Fact]
    public void HashToken_ShouldBeLowerCaseHexSha256OfTheUtf8Bytes()
        => UserSession.HashToken("abc").Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void HashToken_WithEmptyToken_ShouldReturnNull(string token) => UserSession.HashToken(token).Should().BeNull();

    [Fact]
    public void TokenMatches_ShouldCompareTheTokenWithTheStoredHash()
    {
        var stored = UserSession.HashToken("token-1");

        UserSession.TokenMatches(stored, "token-1").Should().BeTrue();
        UserSession.TokenMatches(stored, "token-2").Should().BeFalse();
        UserSession.TokenMatches("token-1", "token-1").Should().BeFalse("a plain token in the database is not accepted");
        UserSession.TokenMatches(null, null).Should().BeFalse();
        UserSession.TokenMatches(stored, null).Should().BeFalse();
    }
}

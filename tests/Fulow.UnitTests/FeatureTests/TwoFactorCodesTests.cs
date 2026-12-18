using FluentAssertions;
using Fulow.Application.Features.Account.TwoFactor;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Domain;
using Moq;

namespace Fulow.UnitTests.FeatureTests;

public class TwoFactorCodesTests
{
    // The secret of the RFC 6238 test vectors, "12345678901234567890" in base32.
    private const string _rfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    private static readonly DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void CodeAt_ShouldMatchTheRfc(long unixSeconds, string expected)
        => TwoFactorCodes.CodeAt(_rfcSecret, TwoFactorCodes.StepOf(DateTimeOffset.FromUnixTimeSeconds(unixSeconds))).Should().Be(expected);

    [Theory]
    [InlineData(-2, false)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void FindStep_ShouldAllowOneStepOfClockDrift(int drift, bool accepted)
    {
        var step = TwoFactorCodes.StepOf(_now) + drift;

        TwoFactorCodes.FindStep(_rfcSecret, TwoFactorCodes.CodeAt(_rfcSecret, step), 0, _now).Should().Be(accepted ? step : null);
    }

    [Fact]
    public void Use_ShouldAcceptACodeOnce()
    {
        var (user, cipher) = UserWithSecret();
        var code = TwoFactorCodes.CodeAt(_rfcSecret, TwoFactorCodes.StepOf(_now));

        TwoFactorCodes.Use(user, code.Insert(3, " "), cipher, _now).Should().BeTrue("a space in the middle is how apps show it");
        TwoFactorCodes.Use(user, code, cipher, _now).Should().BeFalse("the code was used");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("ABCDEF")]
    [InlineData("ABCDEF-GHIJKL")]
    public void Use_ShouldRefuseAnythingElse(string code)
    {
        var (user, cipher) = UserWithSecret();

        TwoFactorCodes.Use(user, code, cipher, _now).Should().BeFalse();
    }

    [Fact]
    public void Use_ShouldUseUpARecoveryCode_WithoutTheKey()
    {
        var codes = TwoFactorCodes.NewRecoveryCodes();
        var user = new User { Id = 1, TwoFactorSecret = "x", TwoFactorRecoveryCodes = [.. codes.Select(TwoFactorCodes.HashOf)] };
        var cipher = new Mock<ISecretCipher>(MockBehavior.Strict).Object;

        codes.Should().HaveCount(TwoFactorCodes.RecoveryCodeCount).And.OnlyHaveUniqueItems();
        user.TwoFactorRecoveryCodes.Should().NotContain(codes);

        TwoFactorCodes.Use(user, codes[3].ToLowerInvariant().Replace("-", ""), cipher, _now).Should().BeTrue();
        TwoFactorCodes.Use(user, codes[3], cipher, _now).Should().BeFalse();
        TwoFactorCodes.Use(user, codes[4], cipher, _now).Should().BeTrue();
        user.TwoFactorRecoveryCodes.Should().HaveCount(8);
    }

    [Fact]
    public void NewSecret_ShouldBe160BitsOfBase32()
    {
        TwoFactorCodes.NewSecret().Should().MatchRegex("^[A-Z2-7]{32}$").And.NotBe(TwoFactorCodes.NewSecret());
        TwoFactorCodes.UriFor("ABC", "Fulow", "a b@c").Should().Be("otpauth://totp/Fulow:a%20b%40c?secret=ABC&issuer=Fulow&algorithm=SHA1&digits=6&period=30");
    }

    private static (User User, ISecretCipher Cipher) UserWithSecret()
    {
        var cipher = new Mock<ISecretCipher>();

        cipher.Setup(c => c.Decrypt("encrypted", "k", "fulow-two-factor:1")).Returns(_rfcSecret);

        return (new User { Id = 1, TwoFactorSecret = "encrypted", TwoFactorKeyId = "k" }, cipher.Object);
    }
}

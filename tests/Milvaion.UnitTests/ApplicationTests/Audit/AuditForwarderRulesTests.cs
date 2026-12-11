using FluentAssertions;
using FluentValidation.TestHelper;
using Milvaion.Application.Audit;
using Milvaion.Application.Features.AuditForwarders;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Types.Classes;
using Moq;
using System.Text;
using System.Text.Json;

namespace Milvaion.UnitTests.ApplicationTests.Audit;

[Trait("Application Unit Tests", "Audit forwarder rules and command validators: settings checks, secret keeping, encryption binding.")]
public class AuditForwarderRulesTests
{
    private const string _secret = "Splunk 11111111-2222-3333-4444-555555555555";

    /// <summary>Reversible stand-in for the real cipher that is bound to the context like the real one.</summary>
    private sealed class FakeCipher(bool configured = true) : ISecretCipher
    {
        public bool IsConfigured => configured;

        public (string EncryptedValue, string KeyId) Encrypt(string value, string context)
            => configured ? (Convert.ToBase64String(Encoding.UTF8.GetBytes($"{context}\n{value}")), "key1") : throw new InvalidOperationException("No key.");

        public string Decrypt(string encryptedValue, string keyId, string context)
        {
            var plain = Encoding.UTF8.GetString(Convert.FromBase64String(encryptedValue));
            var split = plain.IndexOf('\n');

            return plain[..split] == context && keyId == "key1" ? plain[(split + 1)..] : throw new InvalidOperationException("The value cannot be decrypted.");
        }
    }

    private static AuditForwarderSettings Syslog(Action<AuditForwarderSettings> change = null)
    {
        var settings = new AuditForwarderSettings { Host = "siem.example.com", Port = 6514, Protocol = SyslogProtocol.Tls, Format = SyslogFormat.Cef, Facility = 13, AppName = "milvaion" };

        change?.Invoke(settings);

        return settings;
    }

    private static AuditForwarderSettings Http(Action<AuditForwarderSettings> change = null)
    {
        var settings = new AuditForwarderSettings { Url = "https://siem.example.com:8088/services/collector", AuthHeaderName = "Authorization", AuthHeaderValue = _secret };

        change?.Invoke(settings);

        return settings;
    }

    // ---------------------------------------------------------------- name

    [Theory]
    [InlineData("Splunk prod", true)]
    [InlineData("a", true)]
    [InlineData("  Padded  ", true)]
    [InlineData("Ağ günlüğü 2", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("-leading-dash", false)]
    [InlineData("semi;colon", false)]
    [InlineData("new\nline", false)]
    public void ValidateName_ShouldAcceptLettersDigitsAndFewSeparators(string name, bool valid)
        => AuditForwarderRules.ValidateName(name).Should().Be(valid ? null : MessageKey.AuditForwarderInvalidName);

    [Fact]
    public void ValidateName_ShouldRefuseMoreThan100Characters()
    {
        AuditForwarderRules.ValidateName(new string('a', 100)).Should().BeNull();
        AuditForwarderRules.ValidateName(new string('a', 101)).Should().Be(MessageKey.AuditForwarderInvalidName);
    }

    // ---------------------------------------------------------------- syslog

    [Fact]
    public void Validate_ValidSyslog_ShouldPass()
        => AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog()).Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("bad/host")]
    [InlineData("user@host")]
    [InlineData("host;rm")]
    public void Validate_Syslog_WithABadHost_ShouldFail(string host)
        => AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Host = host)).Should().Be(MessageKey.AuditForwarderInvalidSyslog);

    [Theory]
    [InlineData("10.0.0.5")]
    [InlineData("[::1]")]
    [InlineData("siem-1.corp.example.com")]
    [InlineData("localhost")]
    public void Validate_Syslog_WithAcceptableHosts_ShouldPass(string host)
        => AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Host = host)).Should().BeNull();

    [Fact]
    public void Validate_Syslog_HostLongerThan255_ShouldFail()
    {
        AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Host = new string('a', 255))).Should().BeNull();
        AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Host = new string('a', 256))).Should().Be(MessageKey.AuditForwarderInvalidSyslog);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    [InlineData(514, true)]
    [InlineData(65535, true)]
    [InlineData(65536, false)]
    [InlineData(int.MaxValue, false)]
    public void Validate_Syslog_ShouldBoundThePort(int port, bool valid)
        => AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Port = port)).Should().Be(valid ? null : MessageKey.AuditForwarderInvalidSyslog);

    [Fact]
    public void Validate_Syslog_WithNoPort_ShouldPass_ForTheProtocolDefault()
        => AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Port = null)).Should().BeNull();

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(23, true)]
    [InlineData(24, false)]
    public void Validate_Syslog_ShouldBoundTheFacility(int facility, bool valid)
        => AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Facility = facility)).Should().Be(valid ? null : MessageKey.AuditForwarderInvalidSyslog);

    [Fact]
    public void Validate_Syslog_WithAnUndefinedProtocolOrFormat_ShouldFail()
    {
        AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Protocol = (SyslogProtocol)9)).Should().Be(MessageKey.AuditForwarderInvalidSyslog);
        AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.Format = (SyslogFormat)9)).Should().Be(MessageKey.AuditForwarderInvalidSyslog);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("tab\t", false)]
    [InlineData("türkçe", false)]
    [InlineData("milvaion", true)]
    [InlineData("a", true)]
    public void Validate_Syslog_AppName_ShouldBePrintableAscii(string appName, bool valid)
        => AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.AppName = appName)).Should().Be(valid ? null : MessageKey.AuditForwarderInvalidSyslog);

    [Fact]
    public void Validate_Syslog_AppName_ShouldBeAtMost48()
    {
        AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.AppName = new string('a', 48))).Should().BeNull();
        AuditForwarderRules.Validate(AuditForwarderType.Syslog, Syslog(s => s.AppName = new string('a', 49))).Should().Be(MessageKey.AuditForwarderInvalidSyslog);
    }

    // ---------------------------------------------------------------- http and otlp

    [Fact]
    public void Validate_NullSettings_ShouldReportThatSettingsAreRequired()
        => AuditForwarderRules.Validate(AuditForwarderType.Http, null).Should().Be(MessageKey.AuditForwarderSettingsRequired);

    [Fact]
    public void Validate_UnknownType_ShouldFail()
        => AuditForwarderRules.Validate((AuditForwarderType)77, Http()).Should().Be(MessageKey.AuditForwarderInvalidType);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("siem.example.com")]
    [InlineData("/relative/path")]
    [InlineData("ftp://siem.example.com/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user:pass@siem.example.com/")]
    [InlineData("https://user@siem.example.com/")]
    public void Validate_Http_WithABadUrl_ShouldFail(string url)
    {
        AuditForwarderRules.Validate(AuditForwarderType.Http, Http(s => s.Url = url)).Should().Be(MessageKey.AuditForwarderInvalidUrl);
        AuditForwarderRules.Validate(AuditForwarderType.Otlp, Http(s => s.Url = url)).Should().Be(MessageKey.AuditForwarderInvalidUrl);
    }

    [Theory]
    [InlineData("http://localhost:4318")]
    [InlineData("https://siem.example.com/services/collector?channel=abc")]
    [InlineData("  https://padded.example.com  ")]
    [InlineData("HTTPS://UPPER.EXAMPLE.COM")]
    public void Validate_Http_WithGoodUrls_ShouldPass(string url)
        => AuditForwarderRules.Validate(AuditForwarderType.Http, Http(s => s.Url = url)).Should().BeNull();

    [Fact]
    public void Validate_Http_WithAnUndefinedFormat_ShouldFail_ButOtlpIgnoresIt()
    {
        AuditForwarderRules.Validate(AuditForwarderType.Http, Http(s => s.HttpFormat = (HttpAuditFormat)9)).Should().Be(MessageKey.AuditForwarderInvalidUrl);
        AuditForwarderRules.Validate(AuditForwarderType.Otlp, Http(s => s.HttpFormat = (HttpAuditFormat)9)).Should().BeNull();
    }

    [Theory]
    [InlineData("Authorization", true)]
    [InlineData("DD-API-KEY", true)]
    [InlineData("X_Custom.Header~1", true)]
    [InlineData("  Authorization  ", true)]
    [InlineData("Bad Header", false)]
    [InlineData("Bad:Header", false)]
    [InlineData("Bad\r\nInjected: 1", false)]
    [InlineData("Ünicode", false)]
    [InlineData("Host", false)]
    [InlineData("content-type", false)]
    [InlineData("Content-Length", false)]
    [InlineData("Transfer-Encoding", false)]
    [InlineData("Connection", false)]
    [InlineData("User-Agent", false)]
    [InlineData("X-Host", true)]
    public void Validate_Http_HeaderName_ShouldBeAnRfc7230Token(string name, bool valid)
        => AuditForwarderRules.Validate(AuditForwarderType.Http, Http(s => s.AuthHeaderName = name)).Should().Be(valid ? null : MessageKey.AuditForwarderInvalidHeader);

    [Fact]
    public void Validate_Http_HeaderName_LongerThan100_ShouldFail()
        => AuditForwarderRules.Validate(AuditForwarderType.Http, Http(s => s.AuthHeaderName = new string('a', 101))).Should().Be(MessageKey.AuditForwarderInvalidHeader);

    [Theory]
    [InlineData("abc\r\nX-Injected: 1")]
    [InlineData("abc\nX-Injected: 1")]
    [InlineData("abc\rX")]
    public void Validate_Http_HeaderValue_WithLineBreaks_ShouldFail_ToStopHeaderInjection(string value)
        => AuditForwarderRules.Validate(AuditForwarderType.Http, Http(s => s.AuthHeaderValue = value)).Should().Be(MessageKey.AuditForwarderInvalidHeader);

    [Fact]
    public void Validate_Http_HeaderValueWithoutAName_ShouldFail()
        => AuditForwarderRules.Validate(AuditForwarderType.Http, Http(s => s.AuthHeaderName = null)).Should().Be(MessageKey.AuditForwarderInvalidHeader);

    [Fact]
    public void Validate_Http_WithNoCredentialAtAll_ShouldPass()
        => AuditForwarderRules.Validate(AuditForwarderType.Http, Http(s => { s.AuthHeaderName = null; s.AuthHeaderValue = null; })).Should().BeNull();

    // ---------------------------------------------------------------- merge

    [Fact]
    public void Merge_Syslog_ShouldDropHttpFieldsAndTheCredential_AndTrim()
    {
        var updated = Syslog(s => { s.Host = "  siem.example.com "; s.Url = "https://x"; s.AuthHeaderName = "Authorization"; s.AuthHeaderValue = _secret; s.SplunkIndex = "i"; });

        var merged = AuditForwarderRules.Merge(AuditForwarderType.Syslog, updated, stored: null);

        merged.Host.Should().Be("siem.example.com");
        merged.Url.Should().BeNull();
        merged.AuthHeaderName.Should().BeNull();
        merged.AuthHeaderValue.Should().BeNull();
        merged.SplunkIndex.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Merge_Syslog_WithABlankAppName_ShouldUseTheDefault(string appName)
        => AuditForwarderRules.Merge(AuditForwarderType.Syslog, Syslog(s => s.AppName = appName), null).AppName.Should().Be("milvaion");

    [Fact]
    public void Merge_Http_ShouldDropSyslogFields()
    {
        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => { s.Host = "h"; s.Port = 1; }), null);

        merged.Host.Should().BeNull();
        merged.Port.Should().BeNull();
    }

    [Fact]
    public void Merge_Otlp_ShouldDropTheSplunkFields_ButHttpKeepsThemTrimmed()
    {
        var updated = Http(s => { s.SplunkIndex = " idx "; s.SplunkSourceType = " st "; });

        var otlp = AuditForwarderRules.Merge(AuditForwarderType.Otlp, updated, null);
        var http = AuditForwarderRules.Merge(AuditForwarderType.Http, updated, null);

        otlp.SplunkIndex.Should().BeNull();
        otlp.SplunkSourceType.Should().BeNull();
        http.SplunkIndex.Should().Be("idx");
        http.SplunkSourceType.Should().Be("st");
    }

    [Fact]
    public void Merge_ShouldDeduplicateTheFilters_AndTolerateNull()
    {
        var updated = Http(s =>
        {
            s.Outcomes = [AuditOutcome.Failed, AuditOutcome.Failed, AuditOutcome.Denied];
            s.ExcludedActivities = [UserActivity.Login, UserActivity.Login];
        });

        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, updated, null);

        merged.Outcomes.Should().Equal(AuditOutcome.Failed, AuditOutcome.Denied);
        merged.ExcludedActivities.Should().Equal(UserActivity.Login);

        var nulls = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => { s.Outcomes = null; s.ExcludedActivities = null; }), null);

        nulls.Outcomes.Should().BeEmpty();
        nulls.ExcludedActivities.Should().BeEmpty();
    }

    [Fact]
    public void Merge_BlankValueOnTheSameDestination_ShouldKeepTheStoredSecret()
    {
        var stored = Http();
        var updated = Http(s => s.AuthHeaderValue = "");

        AuditForwarderRules.Merge(AuditForwarderType.Http, updated, stored).AuthHeaderValue.Should().Be(_secret);
    }

    [Theory]
    [InlineData("https://other-host.example.com:8088/services/collector")]
    [InlineData("http://siem.example.com:8088/services/collector")]
    [InlineData("https://siem.example.com:9999/services/collector")]
    [InlineData("https://siem.example.com.evil.test:8088/services/collector")]
    public void Merge_BlankValueWhenTheHostSchemeOrPortChanged_ShouldNotHandOverTheStoredSecret(string newUrl)
    {
        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => { s.Url = newUrl; s.AuthHeaderValue = null; }), Http());

        merged.AuthHeaderValue.Should().BeNull();
    }

    [Fact]
    public void Merge_BlankValueWhenOnlyThePathChanged_ShouldKeepTheStoredSecret()
    {
        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => { s.Url = "https://SIEM.example.com:8088/other/path"; s.AuthHeaderValue = null; }), Http());

        merged.AuthHeaderValue.Should().Be(_secret);
    }

    [Fact]
    public void Merge_BlankValueWhenTheHeaderNameChanged_ShouldNotKeepTheStoredSecret()
    {
        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => { s.AuthHeaderName = "X-Other"; s.AuthHeaderValue = null; }), Http());

        merged.AuthHeaderValue.Should().BeNull();
    }

    [Fact]
    public void Merge_HeaderNameCaseOnlyChange_ShouldKeepTheStoredSecret()
    {
        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => { s.AuthHeaderName = "AUTHORIZATION"; s.AuthHeaderValue = null; }), Http());

        merged.AuthHeaderValue.Should().Be(_secret);
    }

    [Fact]
    public void Merge_NewValue_ShouldReplaceTheStoredOne()
    {
        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => s.AuthHeaderValue = "Bearer new"), Http());

        merged.AuthHeaderValue.Should().Be("Bearer new");
    }

    [Fact]
    public void Merge_ClearingTheHeaderName_ShouldDropTheValueToo()
    {
        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => { s.AuthHeaderName = "  "; s.AuthHeaderValue = "leftover"; }), Http());

        merged.AuthHeaderName.Should().BeNull();
        merged.AuthHeaderValue.Should().BeNull();
    }

    [Fact]
    public void Merge_WithAnUnparseableUrl_ShouldNotKeepTheStoredSecret()
    {
        var merged = AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => { s.Url = "not a url"; s.AuthHeaderValue = null; }), Http());

        merged.AuthHeaderValue.Should().BeNull();
    }

    [Fact]
    public void Merge_WithoutAStoredForwarder_AndABlankValue_ShouldHaveNoSecret()
        => AuditForwarderRules.Merge(AuditForwarderType.Http, Http(s => s.AuthHeaderValue = null), stored: null).AuthHeaderValue.Should().BeNull();

    // ---------------------------------------------------------------- encryption

    [Fact]
    public void EncryptThenDecrypt_ShouldReturnTheSettings_WithoutTheSecretInTheCipherText()
    {
        var cipher = new FakeCipher();
        var forwarder = new AuditForwarder { Id = Guid.NewGuid(), Type = AuditForwarderType.Http };

        AuditForwarderRules.Encrypt(cipher, forwarder, Http());

        forwarder.KeyId.Should().Be("key1");
        AuditForwarderRules.Decrypt(cipher, forwarder).AuthHeaderValue.Should().Be(_secret);
    }

    [Fact]
    public void Decrypt_ShouldFail_WhenTheRowWasMovedToAnotherForwarderOrType()
    {
        var cipher = new FakeCipher();
        var forwarder = new AuditForwarder { Id = Guid.NewGuid(), Type = AuditForwarderType.Http };

        AuditForwarderRules.Encrypt(cipher, forwarder, Http());

        var otherId = new AuditForwarder { Id = Guid.NewGuid(), Type = forwarder.Type, EncryptedSettings = forwarder.EncryptedSettings, KeyId = forwarder.KeyId };
        var otherType = new AuditForwarder { Id = forwarder.Id, Type = AuditForwarderType.Otlp, EncryptedSettings = forwarder.EncryptedSettings, KeyId = forwarder.KeyId };

        ((Action)(() => AuditForwarderRules.Decrypt(cipher, otherId))).Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain(_secret);
        ((Action)(() => AuditForwarderRules.Decrypt(cipher, otherType))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Decrypt_OfJsonNull_ShouldThrowInvalidOperation_NotReturnNull()
    {
        var cipher = new FakeCipher();
        var forwarder = new AuditForwarder { Id = Guid.NewGuid(), Type = AuditForwarderType.Http };

        (forwarder.EncryptedSettings, forwarder.KeyId) = cipher.Encrypt("null", $"milvaion-audit-forwarder:{forwarder.Id}:{forwarder.Type}");

        ((Action)(() => AuditForwarderRules.Decrypt(cipher, forwarder))).Should().Throw<InvalidOperationException>().WithMessage("*empty*");
    }

    [Fact]
    public void Decrypt_OfGarbageJson_ShouldThrowJsonException()
    {
        var cipher = new FakeCipher();
        var forwarder = new AuditForwarder { Id = Guid.NewGuid(), Type = AuditForwarderType.Http };

        (forwarder.EncryptedSettings, forwarder.KeyId) = cipher.Encrypt("{not json", $"milvaion-audit-forwarder:{forwarder.Id}:{forwarder.Type}");

        ((Action)(() => AuditForwarderRules.Decrypt(cipher, forwarder))).Should().Throw<JsonException>();
    }

    [Fact]
    public void Encrypt_WithoutAKey_ShouldThrow()
        => ((Action)(() => AuditForwarderRules.Encrypt(new FakeCipher(configured: false), new AuditForwarder { Id = Guid.NewGuid() }, Http()))).Should().Throw<InvalidOperationException>();

    [Fact]
    public void TryDecrypt_ShouldReturnNull_InsteadOfThrowing_WhenTheKeyIsGone()
    {
        var forwarder = new AuditForwarder { Id = Guid.NewGuid(), Type = AuditForwarderType.Http };

        AuditForwarderRules.Encrypt(new FakeCipher(), forwarder, Http());
        forwarder.KeyId = "retired";

        AuditForwarderStore.TryDecrypt(new FakeCipher(), forwarder).Should().BeNull();
    }

    // ---------------------------------------------------------------- filter

    [Fact]
    public void Accepts_ShouldCombineTheOutcomeFilterAndTheExclusions()
    {
        var failedLogin = new AuditEvent { Activity = UserActivity.LoginFailed, Outcome = AuditOutcome.Failed };
        var okLogin = new AuditEvent { Activity = UserActivity.Login, Outcome = AuditOutcome.Success };

        new AuditForwarderSettings().Accepts(okLogin).Should().BeTrue("no filter means everything");
        new AuditForwarderSettings { Outcomes = [AuditOutcome.Failed, AuditOutcome.Denied] }.Accepts(okLogin).Should().BeFalse();
        new AuditForwarderSettings { Outcomes = [AuditOutcome.Failed] }.Accepts(failedLogin).Should().BeTrue();
        new AuditForwarderSettings { ExcludedActivities = [UserActivity.LoginFailed] }.Accepts(failedLogin).Should().BeFalse();
        new AuditForwarderSettings { Outcomes = [AuditOutcome.Failed], ExcludedActivities = [UserActivity.LoginFailed] }.Accepts(failedLogin).Should().BeFalse("an exclusion wins over an included outcome");
        new AuditForwarderSettings { Outcomes = null, ExcludedActivities = null }.Accepts(okLogin).Should().BeTrue();
    }

    // ---------------------------------------------------------------- validators

    private static IMilvaLocalizer Localizer()
    {
        var mock = new Mock<IMilvaLocalizer>();

        mock.Setup(l => l[It.IsAny<string>()]).Returns((string key) => new LocalizedValue(key, key));

        return mock.Object;
    }

    [Fact]
    public void CreateValidator_ShouldRefuseABadName_AndMissingSettings()
    {
        var validator = new CreateAuditForwarderCommandValidator(Localizer());

        validator.TestValidate(new CreateAuditForwarderCommand { Name = "", Settings = Http() }).Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(MessageKey.AuditForwarderInvalidName);
        validator.TestValidate(new CreateAuditForwarderCommand { Name = null, Settings = Http() }).Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(MessageKey.AuditForwarderInvalidName);
        validator.TestValidate(new CreateAuditForwarderCommand { Name = "ok", Settings = null }).Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(MessageKey.AuditForwarderSettingsRequired);
        validator.TestValidate(new CreateAuditForwarderCommand { Name = "ok", Settings = Http() }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void UpdateValidator_ShouldRefuseABadName_AndMissingSettings()
    {
        var validator = new UpdateAuditForwarderCommandValidator(Localizer());

        validator.TestValidate(new UpdateAuditForwarderCommand { Name = ";", Settings = Http() }).Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(MessageKey.AuditForwarderInvalidName);
        validator.TestValidate(new UpdateAuditForwarderCommand { Name = "ok", Settings = null }).Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(MessageKey.AuditForwarderSettingsRequired);
        validator.TestValidate(new UpdateAuditForwarderCommand { Name = "ok", Settings = Syslog() }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void CommandToString_ShouldNeverIncludeTheSettingsOrTheCredential()
    {
        var create = new CreateAuditForwarderCommand { Name = "n", Type = AuditForwarderType.Http, Enabled = true, Settings = Http() };
        var update = new UpdateAuditForwarderCommand { Id = Guid.NewGuid(), Name = "n", Enabled = true, Settings = Http() };

        create.ToString().Should().NotContain(_secret).And.NotContain("siem.example.com");
        update.ToString().Should().NotContain(_secret).And.NotContain("siem.example.com");
    }
}

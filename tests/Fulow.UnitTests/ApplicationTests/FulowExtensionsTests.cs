using FluentAssertions;
using Fulow.Application.Utils.Extensions;

namespace Fulow.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "FulowExtensions unit tests.")]
public class FulowExtensionsTests
{
    #region IsBase64StringValidLength

    [Fact]
    public void IsBase64StringValidLength_ShouldReturnTrue_WhenEmpty() => FulowExtensions.IsBase64StringValidLength("").Should().BeTrue();

    [Fact]
    public void IsBase64StringValidLength_ShouldReturnTrue_WhenNull() => FulowExtensions.IsBase64StringValidLength(null).Should().BeTrue();

    [Fact]
    public void IsBase64StringValidLength_ShouldReturnTrue_WhenSmallBase64() => FulowExtensions.IsBase64StringValidLength("SGVsbG8=").Should().BeTrue();

    [Fact]
    public void IsBase64StringValidLength_ShouldReturnFalse_WhenLargerThan1MB()
    {
        // Create a base64 string that decodes to > 1MB
        var largeData = new string('A', 1_500_000); // ~1.07MB decoded
        FulowExtensions.IsBase64StringValidLength(largeData).Should().BeFalse();
    }

    [Fact]
    public void IsBase64StringValidLength_ShouldHandleDoublePaddedBase64() => FulowExtensions.IsBase64StringValidLength("SA==").Should().BeTrue();

    [Fact]
    public void IsBase64StringValidLength_ShouldHandleSinglePaddedBase64() => FulowExtensions.IsBase64StringValidLength("SGU=").Should().BeTrue();

    [Fact]
    public void IsBase64StringValidLength_ShouldHandleNoPaddingBase64() => FulowExtensions.IsBase64StringValidLength("SGVs").Should().BeTrue();

    #endregion

    #region IsBase64StringHasValidFileExtension

    [Fact]
    public void IsBase64StringHasValidFileExtension_ShouldReturnTrue_WhenEmpty() => FulowExtensions.IsBase64StringHasValidFileExtension("").Should().BeTrue();

    [Fact]
    public void IsBase64StringHasValidFileExtension_ShouldReturnTrue_WhenNull() => FulowExtensions.IsBase64StringHasValidFileExtension(null).Should().BeTrue();

    [Fact]
    public void IsBase64StringHasValidFileExtension_ShouldReturnTrue_ForJpegDataUri()
    {
        var dataUri = "data:image/jpeg;base64,/9j/4AAQSkZJRg==";
        FulowExtensions.IsBase64StringHasValidFileExtension(dataUri).Should().BeTrue();
    }

    [Fact]
    public void IsBase64StringHasValidFileExtension_ShouldReturnTrue_ForPngDataUri()
    {
        var dataUri = "data:image/png;base64,iVBORw0KGgo=";
        FulowExtensions.IsBase64StringHasValidFileExtension(dataUri).Should().BeTrue();
    }

    [Fact]
    public void IsBase64StringHasValidFileExtension_ShouldReturnFalse_ForUnsupportedMimeType()
    {
        var dataUri = "data:application/pdf;base64,JVBERi0=";
        FulowExtensions.IsBase64StringHasValidFileExtension(dataUri).Should().BeFalse();
    }

    [Fact]
    public void IsBase64StringHasValidFileExtension_ShouldReturnFalse_WhenNoDataPrefix() => FulowExtensions.IsBase64StringHasValidFileExtension("SGVsbG8=").Should().BeFalse();

    #endregion

    #region IsValidDataUri

    [Fact]
    public void IsValidDataUri_ShouldReturnTrue_ForValidJpegDataUri()
    {
        var dataUri = "data:image/jpeg;base64,/9j/4AAQSkZJRg==";
        FulowExtensions.IsValidDataUri(dataUri).Should().BeTrue();
    }

    [Fact]
    public void IsValidDataUri_ShouldReturnFalse_ForInvalidFormat() => FulowExtensions.IsValidDataUri("not-a-data-uri").Should().BeFalse();

    [Fact]
    public void IsValidDataUri_ShouldReturnFalse_ForEmptyString() => FulowExtensions.IsValidDataUri("").Should().BeFalse();

    #endregion

    #region DataUriToPlainText

    [Fact]
    public void DataUriToPlainText_ShouldReturnEmpty_WhenNull() => FulowExtensions.DataUriToPlainText(null).Should().BeEmpty();

    [Fact]
    public void DataUriToPlainText_ShouldReturnEmpty_WhenEmpty() => FulowExtensions.DataUriToPlainText("").Should().BeEmpty();

    [Fact]
    public void DataUriToPlainText_ShouldReturnEmpty_WhenInvalidFormat() => FulowExtensions.DataUriToPlainText("no-base64-marker").Should().BeEmpty();

    [Fact]
    public void DataUriToPlainText_ShouldDecodeValidDataUri()
    {
        // "Hello" = SGVsbG8=
        var dataUri = "data:text/plain;base64,SGVsbG8=";
        var result = FulowExtensions.DataUriToPlainText(dataUri);
        result.Should().NotBeEmpty();
        System.Text.Encoding.UTF8.GetString(result).Should().Be("Hello");
    }

    #endregion

    #region GetCurrentEnvironment / IsCurrentEnvProduction

    [Fact]
    public void IsCurrentEnvProduction_ShouldReturnFalse_InTestEnvironment() => FulowExtensions.IsCurrentEnvProduction().Should().BeFalse();

    [Fact]
    public void GetCurrentEnvironment_ShouldReturnString()
    {
        var result = FulowExtensions.GetCurrentEnvironment();
        result.Should().NotBeNull();
    }

    #endregion

    #region UrlRegex

    [Fact]
    public void UrlRegex_ShouldMatchValidHttpUrl() => FulowExtensions.UrlRegex().IsMatch("http://example.com").Should().BeTrue();

    [Fact]
    public void UrlRegex_ShouldMatchValidHttpsUrl() => FulowExtensions.UrlRegex().IsMatch("https://example.com/path").Should().BeTrue();

    [Fact]
    public void UrlRegex_ShouldNotMatchInvalidUrl() => FulowExtensions.UrlRegex().IsMatch("not-a-url").Should().BeFalse();

    #endregion
}

using ZxDownloader.Core.Services;
using Xunit;

namespace ZxDownloader.Tests;

public class UrlValidatorTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("http://example.com/video.mp4")]
    [InlineData("https://example.fr/path?query=1&x=2#frag")]
    public void ValidUrls_Accepted(string url) => Assert.Null(UrlValidator.Validate(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyInput_Rejected(string? input) => Assert.NotNull(UrlValidator.Validate(input));

    [Theory]
    [InlineData("pas-une-url")]
    [InlineData("ftp://example.com/file")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://")]
    public void InvalidUrls_Rejected(string input) => Assert.NotNull(UrlValidator.Validate(input));

    [Fact]
    public void ErrorMessage_IsFrench()
    {
        var error = UrlValidator.Validate("bleu");
        Assert.Contains("URL", error!);
    }

    [Fact]
    public void ExtractUrls_MultipleLines()
    {
        var text = "voici ma vidéo : https://youtu.be/abc123\net aussi https://example.org/x.mp4";
        var urls = UrlValidator.ExtractUrls(text);
        Assert.Equal(2, urls.Count);
    }

    [Fact]
    public void ExtractUrls_EmptyText() => Assert.Empty(UrlValidator.ExtractUrls("   "));
}

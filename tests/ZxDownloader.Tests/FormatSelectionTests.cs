using Microsoft.Extensions.Logging.Abstractions;
using ZxDownloader.Core;
using ZxDownloader.Core.Services;
using ZxDownloader.DownloadEngine;
using Xunit;

namespace ZxDownloader.Tests;

public class FormatSelectionTests
{
    private static YtDlpDownloadEngine CreateEngine() =>
        new(new ComponentLocator(NullLogger<ComponentLocator>.Instance),
            new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            NullLogger<YtDlpDownloadEngine>.Instance);

    [Fact]
    public void BestQuality_UsesBestVideoPlusAudio()
    {
        var engine = CreateEngine();
        Assert.Equal("bestvideo*+bestaudio/best", engine.BuildFormatSelector(FormatChoice.MeilleureQualite));
    }

    [Fact]
    public void SpecificResolution_LimitsHeight()
    {
        var engine = CreateEngine();
        Assert.Equal("bestvideo[height<=2160]+bestaudio/best[height<=2160]",
            engine.BuildFormatSelector(FormatChoice.Resolution, 2160));
        Assert.Equal("bestvideo[height<=4320]+bestaudio/best[height<=4320]",
            engine.BuildFormatSelector(FormatChoice.Resolution, 4320));
    }

    [Theory]
    [InlineData(144)] [InlineData(240)] [InlineData(360)] [InlineData(480)]
    [InlineData(720)] [InlineData(1080)] [InlineData(1440)] [InlineData(2160)] [InlineData(4320)]
    public void AllResolutions_AreSupported(int height)
    {
        var engine = CreateEngine();
        var selector = engine.BuildFormatSelector(FormatChoice.Resolution, height);
        Assert.Contains($"height<={height}", selector);
    }

    [Fact]
    public void VideoOnly_AudioOnly()
    {
        var engine = CreateEngine();
        Assert.Equal("bestvideo/best", engine.BuildFormatSelector(FormatChoice.VideoSeule));
        Assert.Equal("bestaudio/best", engine.BuildFormatSelector(FormatChoice.AudioSeule));
    }
}

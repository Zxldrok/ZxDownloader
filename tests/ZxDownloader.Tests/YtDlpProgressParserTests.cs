using ZxDownloader.Core.Services;
using Xunit;

namespace ZxDownloader.Tests;

public class YtDlpProgressParserTests
{
    private static readonly Guid TaskId = Guid.NewGuid();

    [Fact]
    public void ParsesFullProgressLine()
    {
        var update = YtDlpProgressParser.Parse(
            "[download]  45.6% of   1.23GiB at  5.67MiB/s ETA 00:03", TaskId);

        Assert.NotNull(update);
        Assert.Equal(45.6, update!.Percent!.Value, 3);
        Assert.True(Math.Abs(update.TotalBytes!.Value - 1.23 * 1024.0 * 1024 * 1024) < 1024);
        Assert.True(Math.Abs(update.SpeedBytesPerSecond!.Value - 5.67 * 1024 * 1024) < 1024);
        Assert.Equal(3, update.EtaSeconds!.Value, 3);
    }

    [Fact]
    public void PercentOnly_LeavesUnknownFieldsNull()
    {
        var update = YtDlpProgressParser.Parse(
            "[download]  12.3% of ??-KiB at ??-KiB/s ETA --:--", TaskId);

        Assert.NotNull(update);
        Assert.Equal(12.3, update!.Percent!.Value, 3);
        Assert.Null(update.TotalBytes);   // jamais inventé
        Assert.Null(update.SpeedBytesPerSecond);
        Assert.Null(update.EtaSeconds);
    }

    [Fact]
    public void KiBSizes_AreConverted()
    {
        var update = YtDlpProgressParser.Parse(
            "[download]  90.0% of 512.00KiB at 100.00KiB/s ETA 00:00", TaskId);

        Assert.NotNull(update);
        Assert.Equal(512 * 1024, update!.TotalBytes!.Value);
    }

    [Fact]
    public void NonProgressLines_AreIgnored()
    {
        Assert.Null(YtDlpProgressParser.Parse("[info] Analysing...", TaskId));
        Assert.Null(YtDlpProgressParser.Parse("", TaskId));
        Assert.Null(YtDlpProgressParser.Parse("[Merger] Merging formats into \"out.mp4\"", TaskId));
    }

    [Fact]
    public void Eta_HoursMinutesSeconds()
    {
        var update = YtDlpProgressParser.Parse(
            "[download]  10.0% of   2.00GiB at  1.00MiB/s ETA 01:23:45", TaskId);

        Assert.NotNull(update);
        Assert.Equal(1 * 3600 + 23 * 60 + 45, update!.EtaSeconds!.Value, 1);
    }
}

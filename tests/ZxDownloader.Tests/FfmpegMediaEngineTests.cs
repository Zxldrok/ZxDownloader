using Microsoft.Extensions.Logging.Abstractions;
using ZxDownloader.Core;
using ZxDownloader.Core.Services;
using ZxDownloader.MediaEngine;
using Xunit;

namespace ZxDownloader.Tests;

/// <summary>
/// Tests d'intégration réels avec FFmpeg (présent sur le système de test).
/// Génère un média valide, puis teste conversion, copie de flux et sondage.
/// </summary>
public sealed class FfmpegMediaEngineTests
{
    private static FfmpegMediaEngine CreateEngine() =>
        new(new ComponentLocator(NullLogger<ComponentLocator>.Instance),
            new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            NullLogger<FfmpegMediaEngine>.Instance);

    private static string CreateTestWav(string dir)
    {
        var engine = CreateEngine();
        var ffmpeg = engine.ResolveExecutablePath()
            ?? throw new EngineException("FFmpeg requis pour ce test d'intégration.");

        var path = Path.Combine(dir, $"test_{Guid.NewGuid():N}.wav");
        var result = new ProcessRunner(NullLogger<ProcessRunner>.Instance).RunAsync(
            ffmpeg,
            ["-hide_banner", "-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-ar", "44100", path],
            timeout: TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

        Assert.True(result.Success, $"Génération du WAV de test échouée : {result.StandardError}");
        Assert.True(File.Exists(path));
        return path;
    }

    [Fact]
    public void Ffmpeg_IsDetected()
    {
        var path = CreateEngine().ResolveExecutablePath();
        Assert.NotNull(path);
        Assert.True(File.Exists(path!));
    }

    [Fact]
    public async Task Version_IsReported()
    {
        var version = await CreateEngine().GetVersionAsync();
        Assert.NotNull(version);
        Assert.Contains("ffmpeg", version!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Convert_WavToMp3_WithBitrate()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"zxtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var wav = CreateTestWav(dir);
            var engine = CreateEngine();

            var output = await engine.ConvertAsync(wav, "mp3", AudioBitrate.K192, streamCopyWhenPossible: false);

            Assert.True(File.Exists(output));
            Assert.True(new FileInfo(output).Length > 0);
            Assert.EndsWith(".mp3", output);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Convert_SameContainer_UsesStreamCopy()
    {
        // wav → wav : copie de flux, pas de ré-encoding.
        var dir = Path.Combine(Path.GetTempPath(), $"zxtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var wav = CreateTestWav(dir);
            var engine = CreateEngine();
            var output = await engine.ConvertAsync(wav, "wav", null, streamCopyWhenPossible: true);
            Assert.True(File.Exists(output));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Probe_DetectsAudioCodec()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"zxtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var wav = CreateTestWav(dir);
            var probe = await CreateEngine().ProbeAsync(wav);
            Assert.True(probe.Success);
            Assert.Contains("pcm_s16le", probe.AudioCodecs);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Convert_UnsupportedExtension_IsRejected()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"zxtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var wav = CreateTestWav(dir);
            await Assert.ThrowsAsync<EngineException>(
                () => CreateEngine().ConvertAsync(wav, "xyz", null, false));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

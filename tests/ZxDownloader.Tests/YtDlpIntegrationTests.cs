using Microsoft.Extensions.Logging.Abstractions;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;
using ZxDownloader.DownloadEngine;
using ZxDownloader.MediaEngine;
using Xunit;

namespace ZxDownloader.Tests;

/// <summary>
/// Tests d'intégration réels avec yt-dlp et un média public légitime
/// (échantillon de test de download.samplelib.com, ~5 secondes).
/// Ces tests nécessitent un accès réseau ; ils sont marqués « Integration ».
/// </summary>
[Trait("Category", "Integration")]
public sealed class YtDlpIntegrationTests
{
    // Échantillon vidéo public de test (licence libre, fichier de démonstration).
    private const string TestUrl = "https://download.samplelib.com/mp4/sample-5s.mp4";

    private static bool NetworkAvailable()
    {
        try
        {
            using var client = new System.Net.Http.HttpClient();
            client.Timeout = TimeSpan.FromSeconds(5);
            client.GetAsync("https://download.samplelib.com/").GetAwaiter().GetResult();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static YtDlpDownloadEngine CreateEngine()
    {
        var locator = new ComponentLocator(NullLogger<ComponentLocator>.Instance);
        var mediaEngine = new FfmpegMediaEngine(locator, new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            NullLogger<FfmpegMediaEngine>.Instance);
        return new YtDlpDownloadEngine(locator, new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            NullLogger<YtDlpDownloadEngine>.Instance, mediaEngine);
    }

    [Fact]
    public async Task YtDlp_IsDetected_WithVersion()
    {
        var engine = CreateEngine();
        var path = engine.ResolveExecutablePath();
        Assert.NotNull(path);
        var version = await engine.GetVersionAsync();
        Assert.NotNull(version);
        Assert.Matches(@"^\d{4}\.\d{2}\.\d{2}", version!); // format date yt-dlp
    }

    [Fact]
    public async Task Analyze_ReturnsMetadata()
    {
        if (!NetworkAvailable()) return; // pas de réseau : test ignoré

        var info = await CreateEngine().AnalyzeAsync(TestUrl);

        Assert.NotNull(info.Id);
        Assert.NotNull(info.Title);
        Assert.NotNull(info.Formats);
        Assert.NotEmpty(info.Formats);
        // Le fichier samplelib.com est un MP4 minimal avec un seul flux combiné
        // (vcodec=null, audio_ext=none) — yt-dlp ne détecte ni vidéo ni audio
        // distincts. On vérifie seulement qu'au moins un format est présent.
    }

    [Fact]
    public async Task Download_ProducesFile_WithRealProgress()
    {
        if (!NetworkAvailable()) return;

        var dir = Path.Combine(Path.GetTempPath(), $"zxint_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var engine = CreateEngine();
            var updates = new List<ProgressUpdate>();
            engine.Progress += (_, u) => updates.Add(u);

            var task = new DownloadTask
            {
                SourceUrl = TestUrl,
                Title = "sample-5s",
                Kind = TaskKind.Video,
                DestinationFolder = dir,
                SelectedFormatLabel = "Meilleure qualité",
                OutputContainer = "mp4",
            };

            var outputPath = await engine.DownloadAsync(task, CancellationToken.None);

            Assert.True(File.Exists(outputPath));
            Assert.True(new FileInfo(outputPath).Length > 0);
            Assert.Equal(dir, Path.GetDirectoryName(outputPath));

            // La progression structurée a été émise par le moteur réel.
            Assert.NotEmpty(updates);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidUrl_FailsGracefully()
    {
        if (!NetworkAvailable()) return;

        await Assert.ThrowsAsync<EngineException>(
            () => CreateEngine().AnalyzeAsync("https://this-domain-does-not-exist-9z8x7v6u.example/x"));
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;
using ZxDownloader.DownloadEngine;
using Xunit;

namespace ZxDownloader.Tests;

/// <summary>
/// Tests de régression du moteur yt-dlp (audit phase 2) :
/// - un élément de liste sans URL ne doit pas hériter de l'URL de la liste ;
/// - la détection du fichier produit doit ignorer les fichiers temporaires
///   (.part/.ytdl/.tmp) et les stubs vides.
/// Ces tests utilisent un faux lanceur de processus : aucun yt-dlp réel requis.
/// </summary>
public sealed class YtDlpEngineTests : IDisposable
{
    private readonly string _tempFolder;

    public YtDlpEngineTests()
    {
        _tempFolder = Path.Combine(Path.GetTempPath(), $"zxengine-{Guid.NewGuid():N}");
        // Le dossier doit exister : les fichiers de test sont écrits AVANT
        // DownloadAsync (le moteur le recrée, mais pas les fixtures).
        Directory.CreateDirectory(_tempFolder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempFolder))
        {
            try { Directory.Delete(_tempFolder, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task PlaylistEntryWithoutUrl_DoesNotInheritPlaylistUrl()
    {
        var json = """
            {"_type":"playlist","id":"PLtest","title":"Ma liste",
             "webpage_url":"https://example.com/playlist",
             "entries":[
               {"id":"aaa","title":"Vidéo A","url":"https://example.com/a","duration":100},
               {"id":"bbb","title":"Vidéo B"},
               {"id":"ccc","title":"Vidéo C","url":""}
             ]}
            """;
        var runner = new FakeProcessRunner();
        runner.Behavior = (_, _) => new ProcessResult { ExitCode = 0, StandardOutput = json };
        var engine = new YtDlpDownloadEngine(new FakeComponentLocator(), runner, NullLogger<YtDlpDownloadEngine>.Instance);

        var info = await engine.AnalyzeAsync("https://example.com/playlist");

        Assert.True(info.IsPlaylist);
        Assert.Equal(3, info.PlaylistItems.Count);
        Assert.Equal("https://example.com/a", info.PlaylistItems[0].Url);
        // Champ absent ou vide → chaîne vide, PAS l'URL de la liste (bug
        // initial : chaque élément héritait de l'URL de la liste → N fois la
        // même liste téléchargée).
        Assert.Equal(string.Empty, info.PlaylistItems[1].Url);
        Assert.Equal(string.Empty, info.PlaylistItems[2].Url);
    }

    [Fact]
    public async Task Download_Fallback_IgnoresTemporaryPartialFile()
    {
        // Dossier de destination partagé : le produit complet de cette tâche et
        // un « .part » plus récent d'un téléchargement concurrent. L'ancien
        // repli 1 (fichier le plus récent dans la fenêtre) retenait le .part.
        var donePath = Path.Combine(_tempFolder, "video [abc123].mp4");
        var partPath = Path.Combine(_tempFolder, "video [abc123].f456.mp4.part");
        File.WriteAllBytes(donePath, [1, 2, 3]);
        File.WriteAllBytes(partPath, [1, 2]);
        File.SetLastWriteTimeUtc(partPath, DateTime.UtcNow.AddSeconds(5)); // le .part est le plus récent

        var runner = new FakeProcessRunner();
        // Sortie 0 mais aucun « Destination: » dans stdout → repli 1
        // (fichier le plus récent dans la fenêtre de la tâche).
        runner.Behavior = (_, _) => new ProcessResult { ExitCode = 0, StandardOutput = "[info] aucune destination capturée" };
        var engine = new YtDlpDownloadEngine(new FakeComponentLocator(), runner, NullLogger<YtDlpDownloadEngine>.Instance);

        var task = new DownloadTask
        {
            SourceUrl = "https://www.youtube.com/watch?v=abc123",
            Title = "video",
            DestinationFolder = _tempFolder,
            StartedAtUtc = DateTime.UtcNow.AddSeconds(-30),
        };

        var output = await engine.DownloadAsync(task);
        Assert.Equal(donePath, output); // le produit complet, pas le .part
    }

    [Fact]
    public async Task Download_EmptyStub_IsRejected()
    {
        // Stub à zero octet (fusion interrompue, écriture manquée) : il existe
        // mais ne doit pas passer pour un produit réussi.
        var stubPath = Path.Combine(_tempFolder, "video [abc123].mp4");
        File.WriteAllBytes(stubPath, []);

        var runner = new FakeProcessRunner();
        runner.Behavior = (_, _) => new ProcessResult
        {
            ExitCode = 0,
            StandardOutput = $"[info] Destination: {stubPath}",
        };
        var engine = new YtDlpDownloadEngine(new FakeComponentLocator(), runner, NullLogger<YtDlpDownloadEngine>.Instance);

        var task = new DownloadTask
        {
            SourceUrl = "https://example.com/v",
            Title = "video",
            DestinationFolder = _tempFolder,
            StartedAtUtc = DateTime.UtcNow.AddSeconds(-30),
        };

        var ex = await Assert.ThrowsAsync<EngineException>(() => engine.DownloadAsync(task));
        Assert.Contains("introuvable", ex.Message);
    }

    /// <summary>Faux lanceur scripté : renvoie le résultat préparé et rejoue la
    /// sortie stdout ligne par ligne vers le callback, comme le vrai
    /// ProcessRunner le fait.</summary>
    private sealed class FakeProcessRunner : IProcessRunner
    {
        public Func<string, IEnumerable<string>, ProcessResult> Behavior { get; set; } =
            (_, _) => new ProcessResult { ExitCode = 0 };

        public Task<ProcessResult> RunAsync(
            string executable,
            IEnumerable<string> arguments,
            CancellationToken ct,
            TimeSpan? timeout,
            Action<string>? onStdOutLine,
            string? workingDirectory)
        {
            var result = Behavior(executable, arguments);
            if (onStdOutLine is not null)
                foreach (var line in result.StandardOutput.Split('\n'))
                    onStdOutLine(line.TrimEnd('\r'));
            return Task.FromResult(result);
        }
    }

    /// <summary>Localisateur trouvant toujours l'exécutable attendu.</summary>
    private sealed class FakeComponentLocator : IComponentLocator
    {
        public string? Find(string executableName) => Path.Combine(Path.GetTempPath(), executableName);
        public void AddSearchFolder(string folder) { }
    }
}

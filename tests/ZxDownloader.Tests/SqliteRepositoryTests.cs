using Microsoft.Extensions.Logging.Abstractions;
using ZxDownloader.Core.Models;
using ZxDownloader.Persistence;
using Xunit;

namespace ZxDownloader.Tests;

public class SqliteRepositoryTests : IDisposable
{
    private readonly string _dbPath;
    private readonly SqliteRepository _repository;

    public SqliteRepositoryTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"zxtest_{Guid.NewGuid():N}.db");
        _repository = new SqliteRepository(_dbPath, NullLogger<SqliteRepository>.Instance);
    }

    private static DownloadTask CreateTask(string title = "Test vidéo") =>
        new()
        {
            SourceUrl = "https://example.com/video",
            Title = title,
            Kind = TaskKind.Video,
            Status = DownloadStatus.Termine,
            SelectedFormatLabel = "1080p",
            OutputFilePath = @"C:\Downloads\video.mp4",
            ProgressPercent = 100,
        };

    [Fact]
    public async Task SaveAndGet_RoundTrips()
    {
        var task = CreateTask();
        await _repository.SaveAsync(task);

        var loaded = await _repository.GetAsync(task.Id);
        Assert.NotNull(loaded);
        Assert.Equal(task.SourceUrl, loaded!.SourceUrl);
        Assert.Equal(task.Title, loaded.Title);
        Assert.Equal(task.Status, loaded.Status);
        Assert.Equal(task.SelectedFormatLabel, loaded.SelectedFormatLabel);
    }

    [Fact]
    public async Task History_SurvivesReopen()
    {
        var task = CreateTask("Historique persistant");
        await _repository.SaveAsync(task);

        // Rouvre la base comme après un redémarrage de l'application.
        var reopened = new SqliteRepository(_dbPath, NullLogger<SqliteRepository>.Instance);
        var all = await reopened.GetAllAsync();
        Assert.Contains(all, t => t.Title == "Historique persistant");
    }

    [Fact]
    public async Task Search_FindsByTitle()
    {
        await _repository.SaveAsync(CreateTask("Recette cuisine"));
        await _repository.SaveAsync(CreateTask("Concert live"));

        var results = await _repository.SearchAsync("cuisine");
        Assert.Single(results);
    }

    [Fact]
    public async Task Update_ReflectsProgress()
    {
        var task = CreateTask();
        await _repository.SaveAsync(task);
        task.Status = DownloadStatus.Echoue;
        task.ErrorMessage = "Réseau indisponible";
        await _repository.UpdateAsync(task);

        var loaded = await _repository.GetAsync(task.Id);
        Assert.Equal(DownloadStatus.Echoue, loaded!.Status);
        Assert.Equal("Réseau indisponible", loaded.ErrorMessage);
    }

    [Fact]
    public async Task CorruptedDatabase_IsQuarantinedAndRecreated()
    {
        var corruptPath = Path.Combine(Path.GetTempPath(), $"zxcorrupt_{Guid.NewGuid():N}.db");
        // 4096 octets non-SQLite : le fichier est illisible en tant que base.
        File.WriteAllBytes(corruptPath, Enumerable.Repeat((byte)0xAB, 4096).ToArray());

        try
        {
            // Le constructeur ne doit pas propager l'erreur : quarantaine du
            // fichier corrompu puis recréation d'une base vierge — l'application
            // doit pouvoir démarrer même avec un historique illisible.
            var repo = new SqliteRepository(corruptPath, NullLogger<SqliteRepository>.Instance);

            Assert.Empty(await repo.GetAllAsync());

            // Le fichier corrompu est renommé avec un suffixe horodaté (copie
            // conservée et récupérable manuellement), pas supprimé aveuglément.
            var quarantined = Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(corruptPath) + ".corrupt-*");
            Assert.Single(quarantined);

            // La base recréée est fonctionnelle : round-trip complet.
            var task = CreateTask("Après corruption");
            await repo.SaveAsync(task);
            var loaded = await repo.GetAsync(task.Id);
            Assert.Equal("Après corruption", loaded!.Title);
        }
        finally
        {
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(corruptPath) + "*"))
            {
                try { File.Delete(f); } catch (IOException) { }
            }
        }
    }

    public void Dispose()
    {
        try { File.Delete(_dbPath); }
        catch (IOException) { /* fichier verroulé : nettoyé plus tard */ }
    }
}

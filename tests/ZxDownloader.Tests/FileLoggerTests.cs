using ZxDownloader.Core.Services;
using Xunit;

namespace ZxDownloader.Tests;

/// <summary>Tests de la journalisation fichier : format des lignes, rotation par
/// taille, purge des générations et rétention des journaux quotidiens. Chaque
/// test travaille dans un dossier temporaire isolé (aucun impact sur le dossier
/// logs réel de l'application).</summary>
public sealed class FileLoggerTests : IDisposable
{
    private readonly string _folder;

    public FileLoggerTests() => _folder = Path.Combine(Path.GetTempPath(), $"zxlog-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private FileLogger CreateLogger(string name = "app", long maxSize = 512, int generations = 3) =>
        new(Path.Combine(_folder, $"{name}.log"), maxSize, generations);

    [Fact]
    public void Writes_AreAppended_WithLevelAndTimestamp()
    {
        var logger = CreateLogger();
        logger.Info("premier message");
        logger.Warn("second message");

        var content = File.ReadAllText(Path.Combine(_folder, "app.log"));
        Assert.Contains("[INFO] premier message", content);
        Assert.Contains("[WARN] second message", content);
        // Horodatage ISO en tête de chaque ligne.
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T.*Z \[INFO\]", content);
    }

    [Fact]
    public void Rotates_WhenFileExceedsMaxSize()
    {
        var logger = CreateLogger(maxSize: 512);
        // 30 lignes de ~70 caractères ≈ 2,1 Ko : plusieurs rotations attendues.
        for (var i = 0; i < 30; i++) logger.Info(new string('x', 60) + $" ligne {i}");

        var generations = Directory.GetFiles(_folder, "app.*.log");
        Assert.NotEmpty(generations); // au moins une génération archivée, horodatée
        var current = new FileInfo(Path.Combine(_folder, "app.log"));
        Assert.True(current.Length <= 512 + 200, "Le fichier courant doit rester sous le plafond de rotation.");
    }

    [Fact]
    public void PurgeGenerations_KeepsOnlyNewest()
    {
        var logger = CreateLogger(maxSize: 512, generations: 2);
        // 60 lignes ≈ 4,2 Ko → ~8 rotations → au plus 2 générations survivent.
        for (var i = 0; i < 60; i++) logger.Info(new string('y', 60) + $" {i}");

        var generations = Directory.GetFiles(_folder, "app.*.log");
        Assert.NotEmpty(generations); // la rotation a bien eu lieu
        Assert.True(generations.Length <= 2, "Seulement les N dernières générations doivent survivre.");
    }

    [Fact]
    public void PurgeOldLogs_DeletesFilesOlderThanRetention()
    {
        var logger = CreateLogger();
        // Un « vieux » journal quotidien : on fabrique un fichier antérieur.
        var oldFile = Path.Combine(_folder, "zx-downloader-20200101.log");
        File.WriteAllText(oldFile, "ancien contenu");
        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-40));
        logger.Info("message récent");

        logger.PurgeOldLogs();

        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(Path.Combine(_folder, "app.log"))); // le journal courant est intact
    }
}

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;
using ZxDownloader.Core.Services;
using Xunit;

namespace ZxDownloader.Tests;

/// <summary>Moteur factice pour tester le cycle de vie du gestionnaire.</summary>
internal sealed class FakeDownloadEngine : IDownloadEngine
{
    public event EventHandler<ProgressUpdate>? Progress;

    public Func<CancellationToken, Task<string>> Behavior { get; set; } =
        ct => Task.FromResult(@"C:\fake\file.mp4");

    /// <summary>Nombre d'appels DownloadAsync par tâche : prouve qu'une tâche
    /// retirée n'a jamais atteint le moteur, même si un worker avait déjà obtenu
    /// une permission de la file de concurrence.</summary>
    public ConcurrentDictionary<Guid, int> CallsByTask { get; } = new();

    public string? ResolveExecutablePath() => @"C:\fake\yt-dlp.exe";
    public Task<string?> GetVersionAsync(CancellationToken ct = default) => Task.FromResult<string?>("0.0.0-test");
    public Task<MediaInfo> AnalyzeAsync(string url, CancellationToken ct = default) =>
        Task.FromResult(new MediaInfo { Id = url, Url = url });
    public string BuildFormatSelector(FormatChoice choice, int? height = null) => "best";

    public async Task<string> DownloadAsync(DownloadTask task, CancellationToken ct = default)
    {
        CallsByTask.AddOrUpdate(task.Id, 1, (_, n) => n + 1);
        Progress?.Invoke(this, new ProgressUpdate { TaskId = task.Id, Percent = 50 });
        return await Behavior(ct).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Dépôt en mémoire pour les tests du gestionnaire.</summary>
internal sealed class FakeRepository : IDownloadRepository
{
    private readonly Dictionary<Guid, DownloadTask> _store = [];

    public Task SaveAsync(DownloadTask task)
    {
        _store[task.Id] = task;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(DownloadTask task) => SaveAsync(task);

    public Task<IReadOnlyList<DownloadTask>> GetAllAsync() =>
        Task.FromResult((IReadOnlyList<DownloadTask>)_store.Values.ToList());

    public Task<IReadOnlyList<DownloadTask>> SearchAsync(string query) =>
        Task.FromResult((IReadOnlyList<DownloadTask>)_store.Values
            .Where(t => (t.Title ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList());

    public Task<DownloadTask?> GetAsync(Guid id) =>
        Task.FromResult(_store.TryGetValue(id, out var t) ? t : null);

    public Task<bool> DeleteAsync(Guid id) =>
        Task.FromResult(_store.Remove(id));
}

public class DownloadManagerTests
{
    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.True(condition(), "La condition n'a pas été atteinte dans le temps imparti.");
    }

    [Fact]
    public async Task Enqueue_CompletesTask()
    {
        var repo = new FakeRepository();
        var manager = new DownloadManager(new FakeDownloadEngine(), repo, NullLogger<DownloadManager>.Instance);
        var task = NewTask();
        await manager.EnqueueAsync(task);

        await WaitUntilAsync(() => task.Status == DownloadStatus.Termine, TimeSpan.FromSeconds(5));
        Assert.NotNull(task.OutputFilePath);
        Assert.NotNull(await repo.GetAsync(task.Id));
    }

    [Fact]
    public async Task Enqueue_Duplicate_IsRejected()
    {
        var repo = new FakeRepository();
        var manager = new DownloadManager(new FakeDownloadEngine(), repo, NullLogger<DownloadManager>.Instance);
        var task = NewTask();
        await manager.EnqueueAsync(task);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.EnqueueAsync(task));
    }

    [Fact]
    public async Task Pause_AndResume_Lifecycle()
    {
        var engine = new FakeDownloadEngine();
        var started = new TaskCompletionSource<bool>();
        engine.Behavior = ct =>
        {
            started.TrySetResult(true);
            return HangAsync(ct); // attend la annulation (pause)
        };

        static async Task<string> HangAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return "jamais";
        }

        var repo = new FakeRepository();
        var manager = new DownloadManager(engine, repo, NullLogger<DownloadManager>.Instance);
        var task = NewTask();
        await manager.EnqueueAsync(task);
        await started.Task;

        Assert.True(manager.Pause(task.Id));
        await WaitUntilAsync(() => task.Status == DownloadStatus.Pause, TimeSpan.FromSeconds(5));

        // Reprogramme le moteur pour réussir, puis reprend.
        engine.Behavior = ct => Task.FromResult(@"C:\fake\file.mp4");
        Assert.True(manager.ResumeAsync(task.Id));
        await WaitUntilAsync(() => task.Status == DownloadStatus.Termine, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Cancel_MarksTaskCancelled()
    {
        var engine = new FakeDownloadEngine();
        var started = new TaskCompletionSource<bool>();
        engine.Behavior = ct =>
        {
            started.TrySetResult(true);
            return HangAsync(ct);
        };

        static async Task<string> HangAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return "jamais";
        }

        var manager = new DownloadManager(engine, new FakeRepository(), NullLogger<DownloadManager>.Instance);
        var task = NewTask();
        await manager.EnqueueAsync(task);
        await started.Task;

        await manager.CancelAsync(task.Id);
        await WaitUntilAsync(() => task.Status == DownloadStatus.Annule, TimeSpan.FromSeconds(5));
        Assert.True(manager.Remove(task.Id)); // tâche retirée de la file active
    }

    [Fact]
    public async Task Retry_AfterFailure()
    {
        var engine = new FakeDownloadEngine();
        var repo = new FakeRepository();
        var manager = new DownloadManager(engine, repo, NullLogger<DownloadManager>.Instance);

        engine.Behavior = ct => throw new EngineException("Réseau indisponible");
        var task = NewTask();
        await manager.EnqueueAsync(task);
        await WaitUntilAsync(() => task.Status == DownloadStatus.Echoue, TimeSpan.FromSeconds(5));

        engine.Behavior = ct => Task.FromResult(@"C:\fake\file.mp4");
        Assert.True(manager.RetryAsync(task.Id));
        await WaitUntilAsync(() => task.Status == DownloadStatus.Termine, TimeSpan.FromSeconds(5));
        Assert.Equal(1, task.RetryCount);
    }

    [Fact]
    public async Task RemoveWhileQueued_NeverStartsDownload()
    {
        var engine = new FakeDownloadEngine();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Behavior = ct =>
        {
            started.TrySetResult(true);
            return releaseA.Task; // A reste bloqué jusqu'à la libération
        };

        var manager = new DownloadManager(engine, new FakeRepository(), NullLogger<DownloadManager>.Instance);
        manager.MaxConcurrent = 1; // A occupe le seul worker ; B attend dans la file

        // URLs distinctes : le garde anti-conflit (Phase 4) refuse deux
        // téléchargements de la même URL vers le même dossier tant qu'ils ne
        // sont pas terminés — ce test porte sur la file et le retrait, pas sur
        // l'unicité des URLs.
        var a = NewTask("https://example.com/a");
        await manager.EnqueueAsync(a);
        await started.Task;

        var b = NewTask("https://example.com/b");
        await manager.EnqueueAsync(b); // en file : la permission est occupée
        Assert.True(manager.Remove(b.Id)); // une tâche EnAttente est retirables

        // C : une fois A libéré, la file doit se vider proprement ; B ne doit
        // jamais avoir été téléchargé (ré-contrôle du suivi après l'attente de
        // permission — sinon un worker qui vient d'obtenir sa permission
        // téléchargerait une tâche déjà supprimée).
        var c = NewTask("https://example.com/c");
        await manager.EnqueueAsync(c);
        releaseA.TrySetResult(@"C:\fake\a.mp4");

        await WaitUntilAsync(() => c.Status == DownloadStatus.Termine, TimeSpan.FromSeconds(5));
        Assert.False(engine.CallsByTask.ContainsKey(b.Id));
        Assert.Equal(DownloadStatus.EnAttente, b.Status); // la tâche retirée est laissée intacte
    }

    [Fact]
    public async Task Cancel_CompletedTask_IsRefused()
    {
        var manager = new DownloadManager(new FakeDownloadEngine(), new FakeRepository(), NullLogger<DownloadManager>.Instance);
        var task = NewTask();
        await manager.EnqueueAsync(task);
        await WaitUntilAsync(() => task.Status == DownloadStatus.Termine, TimeSpan.FromSeconds(5));

        // Une tâche terminée n'est pas annulable : son historique (et son fichier)
        // ne doit pas être réécrit par une annulation tardive.
        Assert.False(await manager.CancelAsync(task.Id));
        Assert.Equal(DownloadStatus.Termine, task.Status);
    }

    [Fact]
    public async Task Dispose_CancelsRunningWorker_AndIsIdempotent()
    {
        var engine = new FakeDownloadEngine();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Behavior = ct =>
        {
            started.TrySetResult(true);
            return HangAsync(ct);
        };

        static async Task<string> HangAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return "jamais";
        }

        var manager = new DownloadManager(engine, new FakeRepository(), NullLogger<DownloadManager>.Instance);
        var task = NewTask();
        await manager.EnqueueAsync(task);
        await started.Task;

        manager.Dispose(); // annule les workers en cours et vide la file
        manager.Dispose(); // idempotent : pas d'exception sur un double appel

        Assert.Empty(manager.ActiveTasks);
        // Le worker annulé se déroule de lui-même : la suite ne doit pas se bloquer.
        await Task.Delay(300);
    }

    [Fact]
    public async Task Enqueue_SameUrlActive_IsRejected()
    {
        var engine = new FakeDownloadEngine();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Behavior = ct =>
        {
            started.TrySetResult(true);
            return HangAsync(ct);
        };

        static async Task<string> HangAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            return "jamais";
        }

        var manager = new DownloadManager(engine, new FakeRepository(), NullLogger<DownloadManager>.Instance);
        var a = NewTask();
        await manager.EnqueueAsync(a);
        await started.Task; // A écrit son fichier partiel en ce moment

        // Même URL + même dossier + A non terminée : les deux tâches écriraient
        // le même fichier partiel — le garde refuse le doublon.
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.EnqueueAsync(NewTask()));

        // Une autre URL est légitime…
        await manager.EnqueueAsync(new DownloadTask { SourceUrl = "https://example.com/autre", Title = "Tâche test" });

        // …et une conversion vers la même URL est exemptée : FFmpeg uniquifie
        // ses sorties (BuildOutputPath), donc pas de conflit possible.
        await manager.EnqueueAsync(new DownloadTask
        {
            SourceUrl = "https://example.com/v",
            Kind = TaskKind.Conversion,
            Title = "Conversion test",
        });

        manager.Dispose(); // arrête les workers pendants du test
    }

    [Fact]
    public async Task Enqueue_SameUrl_AfterTerminal_IsAllowed()
    {
        var manager = new DownloadManager(new FakeDownloadEngine(), new FakeRepository(), NullLogger<DownloadManager>.Instance);
        var a = NewTask();
        await manager.EnqueueAsync(a);
        await WaitUntilAsync(() => a.Status == DownloadStatus.Termine, TimeSpan.FromSeconds(5));

        // Re-télécharger une URL déjà achevée est légitime : le garde ne bloque
        // que les tâches dont l'existante n'est pas dans un état terminal.
        var b = NewTask();
        await manager.EnqueueAsync(b);
        await WaitUntilAsync(() => b.Status == DownloadStatus.Termine, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Reconcile_MarksInterruptedTasksAsFailed()
    {
        var repo = new FakeRepository();
        var interrupted = new DownloadTask { SourceUrl = "https://example.com/v1", Title = "Interrompue", Status = DownloadStatus.Telechargement };
        var paused = new DownloadTask { SourceUrl = "https://example.com/v2", Title = "En pause", Status = DownloadStatus.Pause };
        var done = new DownloadTask { SourceUrl = "https://example.com/v3", Title = "Achevée", Status = DownloadStatus.Termine };
        await repo.SaveAsync(interrupted);
        await repo.SaveAsync(paused);
        await repo.SaveAsync(done);

        var manager = new DownloadManager(new FakeDownloadEngine(), repo, NullLogger<DownloadManager>.Instance);
        int repaired = await manager.ReconcileInterruptedAsync();

        // Les statuts non terminaux (téléchargement, pause…) deviennent Échoués
        // avec un message explicite ; les états terminaux restent intacts.
        Assert.Equal(2, repaired);
        Assert.Equal(DownloadStatus.Echoue, interrupted.Status);
        Assert.Contains("interrompue", interrupted.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(DownloadStatus.Echoue, paused.Status);
        Assert.Equal(DownloadStatus.Termine, done.Status);
        Assert.Null(done.ErrorMessage);
    }

    [Fact]
    public async Task Retry_UntrackedHistoryTask_IsRetried()
    {
        var engine = new FakeDownloadEngine(); // comportement par défaut : succès
        var repo = new FakeRepository();
        var manager = new DownloadManager(engine, repo, NullLogger<DownloadManager>.Instance);

        // Tâche échouée persistée mais NON suivie par un worker — cas de l'historique
        // après redémarrage : « Réessayer » doit la recharger du dépôt et la relancer.
        var task = new DownloadTask
        {
            SourceUrl = "https://example.com/v",
            Title = "Historique",
            Status = DownloadStatus.Echoue,
            ErrorMessage = "Réseau indisponible",
        };
        await repo.SaveAsync(task);

        Assert.True(manager.RetryAsync(task.Id)); // rechargement détaché : accepté

        await WaitUntilAsync(() => task.Status == DownloadStatus.Termine, TimeSpan.FromSeconds(5));
        Assert.Equal(1, task.RetryCount);
        Assert.Null(task.ErrorMessage);
    }

    private static DownloadTask NewTask(string url = "https://example.com/v") =>
        new() { SourceUrl = url, Title = "Tâche test" };
}

/// <summary>Contrat du dépôt factice : DeleteAsync doit respecter la sémantique de
/// IDownloadRepository (vrai si une ligne a été supprimée, faux sinon). Garde-fou
/// contre la dérive du double — son implémentation manquante avait cassé la
/// compilation de toute la suite (CS0535).</summary>
public class FakeRepositoryTests
{
    [Fact]
    public async Task DeleteAsync_RemovesRecord_OnlyOnce()
    {
        var repo = new FakeRepository();
        var task = new DownloadTask { SourceUrl = "https://example.com/v", Title = "Tâche test" };
        await repo.SaveAsync(task);

        Assert.True(await repo.DeleteAsync(task.Id));    // ligne supprimée
        Assert.False(await repo.DeleteAsync(task.Id));  // déjà supprimée
        Assert.Null(await repo.GetAsync(task.Id));
    }
}

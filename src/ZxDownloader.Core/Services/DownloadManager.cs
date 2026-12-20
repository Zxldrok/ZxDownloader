using Microsoft.Extensions.Logging;
using ZxDownloader.Core.Models;

namespace ZxDownloader.Core.Services;

/// <summary>
/// Gestionnaire de téléchargement asynchrone : file d'attente avec limite de
/// concurrence, cycle de vie des tâches (pause/reprise via la reprise HTTP
/// partielle de yt-dlp, annulation, retry), sans duplication d'opérations.
/// </summary>
public sealed class DownloadManager : IDisposable
{
    private readonly IDownloadEngine _engine;
    private readonly IDownloadRepository _repository;
    private readonly ILogger<DownloadManager> _logger;
    private readonly IMediaEngine? _mediaEngine;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, TaskState> _tasks = [];
    private readonly ConcurrencyGate _throttle;
    private int _maxConcurrent = 3;

    private sealed class TaskState
    {
        public required DownloadTask Task { get; init; }
        public CancellationTokenSource? Cts { get; set; }
        public Task? RunTask { get; set; }
    }

    /// <summary>
    /// Verrou de concurrence asynchrone : autorise au maximum N exécutions
    /// simultanées avec une file d'attente, et permet de modifier la limite
    /// à chaud (les files d'attente sont réveillées dès que la limite
    /// augmente ; les permissions déjà accordées ne sont pas rétractées).
    /// </summary>
    private sealed class ConcurrencyGate
    {
        private readonly object _lock = new();
        private readonly Queue<TaskCompletionSource<bool>> _waiters = new();
        private int _limit;
        private int _running;

        public ConcurrencyGate(int initialLimit) => _limit = Math.Max(1, initialLimit);

        public async Task AcquireAsync()
        {
            TaskCompletionSource<bool> ticket;
            lock (_lock)
            {
                if (_running < _limit)
                {
                    _running++;
                    return;
                }
                ticket = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Enqueue(ticket);
            }
            await ticket.Task.ConfigureAwait(false);
        }

        public void Release()
        {
            lock (_lock)
            {
                if (_waiters.Count > 0)
                {
                    // Relais direct : la permission passe au suivant, _running inchangé.
                    _waiters.Dequeue().TrySetResult(true);
                }
                else
                {
                    _running--;
                }
            }
        }

        public void SetLimit(int limit)
        {
            lock (_lock)
            {
                _limit = Math.Max(1, limit);
                while (_waiters.Count > 0 && _running < _limit)
                {
                    _running++;
                    _waiters.Dequeue().TrySetResult(true);
                }
            }
        }
    }

    public event EventHandler<DownloadTask>? TaskUpdated;
    public event EventHandler<ProgressUpdate>? ProgressReceived;

    /// <summary>Émises quand une tâche est retirée (bouton Retirer) : les listes
    /// UI (file d'attente, historique) retirent la ligne correspondante.</summary>
    public event EventHandler<DownloadTask>? TaskRemoved;

    public DownloadManager(IDownloadEngine engine, IDownloadRepository repository, ILogger<DownloadManager> logger,
        IMediaEngine? mediaEngine = null)
    {
        _engine = engine;
        _repository = repository;
        _logger = logger;
        _mediaEngine = mediaEngine;
        _throttle = new ConcurrencyGate(_maxConcurrent);
        _engine.Progress += OnEngineProgress;
    }

    private void OnEngineProgress(object? sender, ProgressUpdate update)
    {
        // Le moteur met à jour la tâche partagée ; on relaie pour l'UI.
        lock (_gate)
        {
            if (_tasks.TryGetValue(update.TaskId, out var state))
            {
                var t = state.Task;
                if (update.Percent is not null) t.ProgressPercent = update.Percent;
                if (update.DownloadedBytes is not null) t.DownloadedBytes = update.DownloadedBytes;
                if (update.TotalBytes is not null) t.TotalBytes = update.TotalBytes;
                if (update.SpeedBytesPerSecond is not null) t.SpeedBytesPerSecond = update.SpeedBytesPerSecond;
                if (update.EtaSeconds is not null) t.EtaSeconds = update.EtaSeconds;
            }
        }
        ProgressReceived?.Invoke(this, update);
    }

    public int MaxConcurrent
    {
        get { lock (_gate) return _maxConcurrent; }
        set
        {
            lock (_gate)
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(value));
                _maxConcurrent = value;
            }
            // Applique la nouvelle limite à la file (réveille les attentes si augmentation).
            _throttle.SetLimit(value);
        }
    }

    public IReadOnlyList<DownloadTask> ActiveTasks
    {
        get { lock (_gate) return _tasks.Values.Select(s => s.Task).ToList(); }
    }

    /// <summary>
    /// Ajoute une tâche à la file. L'exécution est détachée : l'appelant
    /// n'est pas bloqué par la durée du téléchargement.
    /// </summary>
    public async Task EnqueueAsync(DownloadTask task, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_tasks.ContainsKey(task.Id))
                throw new InvalidOperationException("Cette tâche est déjà dans la file d'attente.");
            _tasks[task.Id] = new TaskState { Task = task };
        }

        try
        {
            await _repository.SaveAsync(task).ConfigureAwait(false);
            RaiseTaskUpdated(task);

            // Détaché : RunWorkerAsync capture toutes ses propres erreurs.
            _ = Task.Run(() => RunWorkerAsync(task.Id), CancellationToken.None);
        }
        catch
        {
            // La persistance a échoué : la tâche ne doit pas rester « morte » dans
            // la file — aucun worker ne la prendrait et un ré-enqueue serait refusé
            // par le garde anti-doublon ci-dessus. On rollback l'index et on
            // propage l'erreur d'origine.
            lock (_gate) _tasks.Remove(task.Id);
            throw;
        }
    }

    private async Task RunWorkerAsync(Guid taskId)
    {
        TaskState? state;
        lock (_gate)
        {
            // La tâche peut avoir été retirée entre l'attente du worker et son
            // démarrage : sans ce garde, l'indexeur jetait une KeyNotFoundException.
            if (!_tasks.TryGetValue(taskId, out state)) return;
        }

        await _throttle.AcquireAsync().ConfigureAwait(false);

        try
        {
            await ExecuteAsync(state).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Annulation normale : l'état a déjà été mis à jour par ExecuteAsync.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur inattendue sur la tâche {TaskId} ({Title})", taskId, state.Task.Title);
            lock (_gate)
            {
                state.Task.Status = DownloadStatus.Echoue;
                // Un message d'exception vide ne doit pas afficher « Erreur interne : »
                // nu : on retombe sur le type de l'exception pour que l'utilisateur
                // (et le log) aient une piste exploitable.
                var detail = string.IsNullOrWhiteSpace(ex.Message) ? $"{ex.GetType().Name} ({ex.GetType().FullName})" : ex.Message;
                state.Task.ErrorMessage = $"Erreur interne : {detail}";
            }
            // Si la tâche a été retirée pendant son exécution, on ne relaie ni
            // la persistance ni l'événement : la ligne ne doit pas ressusciter.
            bool stillTracked;
            lock (_gate) stillTracked = _tasks.ContainsKey(state.Task.Id);
            if (stillTracked)
            {
                await SafeSaveAsync(state.Task).ConfigureAwait(false);
                RaiseTaskUpdated(state.Task);
            }
        }
        finally
        {
            _throttle.Release();
        }
    }

    private async Task ExecuteAsync(TaskState state)
    {
        var task = state.Task;

        task.StartedAtUtc = DateTime.UtcNow;
        var cts = new CancellationTokenSource();

        // Contrôle d'état + transfert de propriété sous le même verrou :
        // une annulation ou reprise survenant entre deux workers ne peut
        // ni être perdue ni écrasée (atomicité du transfert).
        bool proceed;
        lock (_gate)
        {
            proceed = task.Status is not (DownloadStatus.Annule or DownloadStatus.Echoue or DownloadStatus.Termine);
            if (proceed)
                state.Cts = cts;
        }
        if (!proceed)
            return;

        if (task.Kind == TaskKind.Conversion)
        {
            await ExecuteConversionAsync(state, cts).ConfigureAwait(false);
        }
        else
        {
            lock (_gate)
            {
                task.Status = DownloadStatus.Telechargement;
            }
            await SafeSaveAsync(task).ConfigureAwait(false);
            RaiseTaskUpdated(task);

            try
            {
                var filePath = await _engine.DownloadAsync(task, cts.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    task.OutputFilePath = filePath;
                    task.Status = DownloadStatus.Termine;
                    task.CompletedAtUtc = DateTime.UtcNow;
                    task.ProgressPercent = 100;
                }
            }
            catch (OperationCanceledException)
            {
                // Pause ou annulation explicite : yt-dlp a conservé le fichier partiel
                // et la reprise sera possible.
                // Garde anti-périmée sous verrou : on n'écrit l'état d'annulation
                // que si ce worker possède encore la tâche ET que la tâche n'est
                // pas déjà replanifiée (EnAttente = reprise en cours : le nouveau
                // worker gère l'état, sinon on écrirait Annule par-dessus sa reprise).
                lock (_gate)
                {
                    if (ReferenceEquals(state.Cts, cts) && task.Status != DownloadStatus.EnAttente)
                        task.Status = task.Status == DownloadStatus.Pause ? DownloadStatus.Pause : DownloadStatus.Annule;
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    // Garde anti-périmée (même logique que le chemin d'annulation
                    // ci-dessus) : après une pause→reprise, l'ancien worker peut
                    // sortir sur une exception non-annulation et écraser le statut
                    // du nouveau worker par « Echoue ». On n'écrit que si ce worker
                    // possède encore la tâche et qu'elle n'est pas replanifiée.
                    if (ReferenceEquals(state.Cts, cts) && task.Status != DownloadStatus.EnAttente)
                    {
                        task.Status = DownloadStatus.Echoue;
                        // Un COMException/WinRT peut porter un message vide : on garantit
                        // toujours un détail lisible dans l'UI.
                        task.ErrorMessage = string.IsNullOrWhiteSpace(ex.Message)
                            ? $"{ex.GetType().Name} ({ex.GetType().FullName})"
                            : ex.Message;
                    }
                }
                // Le détail technique (code de sortie, stderr tronqué) voyage dans
                // ProprieteTechnique pour EngineException : on le journalise aussi.
                _logger.LogWarning(ex, "Échec du téléchargement {Url} ({Technical})", task.SourceUrl,
                    (ex as EngineException)?.ProprieteTechnique);
            }
        }

        // Garde « retirée » : si l'utilisateur a supprimé la tâche pendant son
        // exécution, on ne persiste ni ne relaie son état final — sinon la ligne
        // réapparaîtrait dans la file et l'enregistrement d'historique ressusciterait.
        bool stillTracked;
        lock (_gate) stillTracked = _tasks.ContainsKey(task.Id);
        if (stillTracked)
        {
            await SafeSaveAsync(task).ConfigureAwait(false);
            RaiseTaskUpdated(task);
        }
    }

    /// <summary>Notifie les abonnés du changement d'état d'une tâche. Les
    /// gestionnaires (UI, VM) sont isolés : une exception dans un handler ne doit
    /// pas transformer un téléchargement réussi en échec de tâche — c'était la
    /// cause des « Erreur interne : » vides avec fichier déjà téléchargeé.</summary>
    private void RaiseTaskUpdated(DownloadTask task)
    {
        try
        {
            TaskUpdated?.Invoke(this, task);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Gestionnaire TaskUpdated en échec pour la tâche {TaskId} ({Title})", task.Id, task.Title);
        }
    }

    /// <summary>Exécution d'une tâche de conversion via FFmpeg.</summary>
    private async Task ExecuteConversionAsync(TaskState state, CancellationTokenSource cts)
    {
        var task = state.Task;
        var ct = cts.Token;
        if (_mediaEngine is null || task.OutputFilePath is null || task.OutputContainer is null)
        {
            lock (_gate)
            {
                task.Status = DownloadStatus.Echoue;
                task.ErrorMessage = "Conversion impossible : FFmpeg introuvable ou fichier source manquant.";
            }
            return;
        }

        lock (_gate)
        {
            task.Status = DownloadStatus.Conversion;
        }
        await SafeSaveAsync(task).ConfigureAwait(false);
        RaiseTaskUpdated(task);

        try
        {
            var (extension, bitrate) = ParseConversionSpec(task.SelectedFormatId);
            var outputPath = await _mediaEngine.ConvertAsync(
                task.OutputFilePath, extension, bitrate, streamCopyWhenPossible: true, ct)
                .ConfigureAwait(false);
            lock (_gate)
            {
                task.OutputFilePath = outputPath;
                task.Status = DownloadStatus.Termine;
                task.CompletedAtUtc = DateTime.UtcNow;
                task.ProgressPercent = 100;
            }
        }
        catch (OperationCanceledException)
        {
            // Garde anti-périmée sous verrou : annulation obsolète si la tâche
            // a été reprise depuis (propriété transférée ou replanifiée EnAttente).
            lock (_gate)
            {
                if (ReferenceEquals(state.Cts, cts) && task.Status != DownloadStatus.EnAttente)
                    task.Status = task.Status == DownloadStatus.Pause ? DownloadStatus.Pause : DownloadStatus.Annule;
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                task.Status = DownloadStatus.Echoue;
                task.ErrorMessage = ex.Message;
            }
            _logger.LogWarning(ex, "Échec de la conversion de {File}", task.OutputFilePath);
        }
    }

    /// <summary>Interprète la spécification de conversion stockée dans la tâche (« ext|bits »).</summary>
    private static (string Extension, AudioBitrate? Bitrate) ParseConversionSpec(string? spec)
    {
        var parts = (spec ?? string.Empty).Split('|');
        var extension = parts.Length > 0 ? parts[0] : "mp4";
        AudioBitrate? bitrate = null;
        if (parts.Length > 1 && int.TryParse(parts[1], out var kbps) && kbps is > 0 and <= 640)
            bitrate = kbps switch { <= 128 => AudioBitrate.K128, <= 192 => AudioBitrate.K192, <= 256 => AudioBitrate.K256, _ => AudioBitrate.K320 };
        return (extension, bitrate);
    }

    /// <summary>
    /// Pause : interrompt le processus. yt-dlp conserve le fichier partiel ;
    /// la reprise se fait par requête HTTP partielle.
    /// </summary>
    public bool Pause(Guid taskId)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out var state)) return false;
            if (state.Task.Status != DownloadStatus.Telechargement) return false;
            state.Task.Status = DownloadStatus.Pause;
            state.Cts?.Cancel();
        }
        return true;
    }

    /// <summary>Reprise d'une tâche en pause : relance le téléchargement (reprise partielle).</summary>
    public bool ResumeAsync(Guid taskId)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out var state)) return false;
            if (state.Task.Status != DownloadStatus.Pause) return false;
            state.Task.Status = DownloadStatus.EnAttente;
        }
        _ = Task.Run(() => RunWorkerAsync(taskId), CancellationToken.None);
        return true;
    }

    /// <summary>Annulation : interrompt le téléchargement en cours.</summary>
    public async Task<bool> CancelAsync(Guid taskId)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out var state)) return false;
            state.Task.Status = DownloadStatus.Annule;
            state.Cts?.Cancel();
        }
        await Task.CompletedTask.ConfigureAwait(false);
        return true;
    }

    /// <summary>Retente une tâche échouée ou annulée.</summary>
    public bool RetryAsync(Guid taskId)
    {
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out var state)) return false;
            if (state.Task.Status is not (DownloadStatus.Echoue or DownloadStatus.Annule)) return false;
            state.Task.RetryCount++;
            state.Task.Status = DownloadStatus.EnAttente;
            state.Task.ErrorMessage = null;
            state.Task.ProgressPercent = null;
        }
        _ = Task.Run(() => RunWorkerAsync(taskId), CancellationToken.None);
        return true;
    }

    /// <summary>Retire une tâche de la file active ET de l'historique : l'enregistrement
    /// SQLite est supprimé (sinon la ligne ressusciterait au prochain chargement) et
    /// TaskRemoved permet aux listes UI de se mettre à jour. Les tâches en cours
    /// d'exécution (téléchargement, analyse, fusion, conversion) ne sont pas retirables.</summary>
    public bool Remove(Guid taskId)
    {
        DownloadTask removed;
        lock (_gate)
        {
            if (!_tasks.TryGetValue(taskId, out var state))
                return false; // absente de la file : l'appelant gère la suppression d'historique seule
            if (state.Task.Status is DownloadStatus.Telechargement or DownloadStatus.Analyse
                or DownloadStatus.Fusion or DownloadStatus.Conversion)
                return false; // on ne retire pas une tâche en cours d'exécution
            _tasks.Remove(taskId);
            removed = state.Task;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await _repository.DeleteAsync(removed.Id).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Suppression de l'historique impossible pour la tâche {TaskId}", removed.Id);
            }
        });
        TaskRemoved?.Invoke(this, removed);
        return true;
    }

    /// <summary>Notifie le gestionnaire d'une mise à jour de progression externe (fusion, conversion…).</summary>
    public void ReportProgress(ProgressUpdate update) => ProgressReceived?.Invoke(this, update);

    private async Task SafeSaveAsync(DownloadTask task)
    {
        try
        {
            await _repository.UpdateAsync(task).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Échec de la persistance de l'état de la tâche {TaskId}", task.Id);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var state in _tasks.Values)
                state.Cts?.Cancel();
        }
    }
}

using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace ZxDownloader.Core.Services;

/// <summary>
/// Résultat d'une exécution de processus externe.
/// </summary>
public sealed record ProcessResult
{
    public required int ExitCode { get; init; }
    public string StandardOutput { get; init; } = string.Empty;
    public string StandardError { get; init; } = string.Empty;
    public bool TimedOut { get; init; }
    public bool WasCancelled { get; init; }

    public bool Success => ExitCode == 0 && !TimedOut && !WasCancelled;
}

/// <summary>
/// Couche de gestion des processus externes : échappement correct des
/// arguments, capture stdout/stderr, annulation, timeouts et arrêt propre
/// (pas de processus orphelins).
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    /// <summary>Plafond de capture par flux (stdout et stderr). Au-delà, la
    /// sortie est tronquée avec un marqueur explicite : un processus bavard ne
    /// peut pas épuiser la mémoire du client (YT-DLP peut cracher plusieurs
    /// mégaoctets de JSON sur les grandes listes). Le plafond s'applique ligne
    /// par ligne : une ligne unique plus grosse que le plafond passe quand même.
    /// La limite est un budget mémoire en octets ; la capture étant comparée en
    /// caractères UTF-16 (~2 octets par caractère), le plafond effectif est
    /// « limite ÷ 2 » caractères — le budget mémoire réel reste la limite.
    /// </summary>
    public const long DefaultMaxStreamBytes = 32 * 1024 * 1024; // 32 Mo

    private readonly ILogger<ProcessRunner> _logger;
    private readonly long _maxStreamBytes;

    public ProcessRunner(ILogger<ProcessRunner> logger, long maxStreamBytes = DefaultMaxStreamBytes)
    {
        _logger = logger;
        _maxStreamBytes = Math.Max(1, maxStreamBytes);
    }

    public async Task<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        CancellationToken ct = default,
        TimeSpan? timeout = null,
        Action<string>? onStdOutLine = null,
        string? workingDirectory = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg); // échappement géré par .NET, pas de concaténation shell

        using var process = new Process { StartInfo = psi };

        var stdout = new System.Text.StringBuilder();
        var stderr = new System.Text.StringBuilder();
        bool stdoutCapped = false;
        bool stderrCapped = false;

        // Les deux flux sont vidés en lignes (stderr était lu via ReadToEndAsync,
        // illimité) pour que le plafond de capture s'applique aux deux : un
        // processus qui spamme stderr ne doit pas pouvoir épuiser la mémoire
        // non plus.
        async Task DrainStdOutAsync()
        {
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                // Le callback voit toutes les lignes, même au-delà du plafond :
                // la progression ne doit pas être coupée.
                onStdOutLine?.Invoke(line);
                if (stdoutCapped) continue;
                stdout.AppendLine(line);
                // Budget mémoire en octets ↔ caractères UTF-16 (~2 octets par
                // caractère) : la comparaison porte sur « limite ÷ 2 » caractères
                // pour que le budget réel respecte la limite annoncée (revue Phase 2).
                if (stdout.Length >= _maxStreamBytes / 2)
                {
                    stdoutCapped = true;
                    stdout.AppendLine(CappedMarker("stdout", _maxStreamBytes));
                    _logger.LogWarning("Sortie stdout du processus {Executable} tronquée (plafond : {Limit} octets).",
                        executable, _maxStreamBytes);
                }
            }
        }

        async Task DrainStdErrAsync()
        {
            string? line;
            while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                if (stderrCapped) continue;
                stderr.AppendLine(line);
                // Même conversion octets ↔ caractères que stdout (revue Phase 2).
                if (stderr.Length >= _maxStreamBytes / 2)
                {
                    stderrCapped = true;
                    stderr.AppendLine(CappedMarker("stderr", _maxStreamBytes));
                    _logger.LogWarning("Sortie stderr du processus {Executable} tronquée (plafond : {Limit} octets).",
                        executable, _maxStreamBytes);
                }
            }
        }

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Impossible de démarrer {Executable}", executable);
            return new ProcessResult { ExitCode = -1, StandardError = ex.Message };
        }

        // Les flux ne sont lisibles qu'après le démarrage du processus.
        var stdoutTask = DrainStdOutAsync();
        var stderrTask = DrainStdErrAsync();

        // using : le CTS de timeout doit être libéré sur tous les chemins de
        // sortie (sinon chaque RunAsync avec timeout laisse un objet en mémoire
        // — fuite sur les longues sessions). Les lectures ci-dessous
        // (IsCancellationRequested) restent dans la portée du using.
        using var timeoutCts = timeout is null ? null : new CancellationTokenSource(timeout.Value);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts?.Token ?? CancellationToken.None);

        try
        {
            // L'attente elle-même peut être annulée (timeout ou ct utilisateur) :
            // l'await doit être dans le try pour capturer le TaskCanceledException.
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await KillSafelyAsync(process).ConfigureAwait(false);

            // Les tâches de vidage se terminent dès que les pipes du processus
            // tué sont fermées ; on les attend avec un garde-fou court.
            await Task.WhenAny(stdoutTask, stderrTask, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);

            return new ProcessResult
            {
                ExitCode = -1,
                StandardOutput = DrainText(stdoutTask, stdout),
                StandardError = DrainText(stderrTask, stderr),
                TimedOut = timeoutCts?.IsCancellationRequested ?? false,
                WasCancelled = ct.IsCancellationRequested,
            };
        }

        // Attend la fin du vidage des flux (avec garde-fou).
        var drainTimeout = TimeSpan.FromSeconds(5);
        await Task.WhenAny(stdoutTask, stderrTask, Task.Delay(drainTimeout)).ConfigureAwait(false);

        var result = new ProcessResult
        {
            ExitCode = process.ExitCode,
            StandardOutput = DrainText(stdoutTask, stdout),
            StandardError = DrainText(stderrTask, stderr),
            TimedOut = timeoutCts?.IsCancellationRequested ?? false,
            WasCancelled = ct.IsCancellationRequested,
        };

        if (!result.Success)
            _logger.LogWarning("Processus {Executable} a terminé avec le code {Code} (timeout={Timeout}, annulé={Cancelled})",
                executable, result.ExitCode, result.TimedOut, result.WasCancelled);

        return result;
    }

    /// <summary>Retourne le contenu vidé du flux si la tâche de vidage est
    /// terminée ; sinon signale explicitement que la sortie n'a pas pu être lue.
    /// Lire un StringBuilder pendant qu'une tâche de vidage encore active y
    /// écrit est une course (corruption/troncature silencieuse) : avant ce
    /// garde-fou, un processus tué dont les pipes restaient ouverts produisait
    /// une sortie tronquée ou corrompue sans trace.</summary>
    private static string DrainText(Task drainTask, System.Text.StringBuilder buffer) =>
        drainTask.IsCompleted ? buffer.ToString()
            : "[vidage des flux toujours actif au garde-fou : sortie non lue]";

    /// <summary>Marqueur explicite inséré dans un flux tronqué : la sortie est
    /// partielle et il ne faut pas la confondre avec un processus silencieux.
    /// Le plafond s'applique ligne par ligne (une ligne unique plus grosse que
    /// le plafond passe quand même — le vidage ne peut pas l'interrompre sans
    /// risquer de casser la sortie légitime).</summary>
    private static string CappedMarker(string stream, long limit) =>
        $"[{stream} tronqué : plafond de capture de {limit:N0} octets atteint — sortie partielle]";

    private static async Task KillSafelyAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var killTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(killTimeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Le processus est déjà mort ou inaccessible : journalisé, pas propagé.
            Console.Error.WriteLine($"Échec d'arrêt propre du processus : {ex.Message}");
        }
    }
}

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        CancellationToken ct = default,
        TimeSpan? timeout = null,
        Action<string>? onStdOutLine = null,
        string? workingDirectory = null);
}

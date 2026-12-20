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
    private readonly ILogger<ProcessRunner> _logger;

    public ProcessRunner(ILogger<ProcessRunner> logger) => _logger = logger;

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

        async Task DrainStdOutAsync()
        {
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                stdout.AppendLine(line);
                onStdOutLine?.Invoke(line);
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
        var stderrTask = process.StandardError.ReadToEndAsync();

        var timeoutCts = timeout is null ? null : new CancellationTokenSource(timeout.Value);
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

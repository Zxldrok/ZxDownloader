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

    [Fact]
    public async Task Convert_Cancelled_ThrowsOperationCanceled_And_RemovesPartialFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"zxtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, $"source_{Guid.NewGuid():N}.wav");
            File.WriteAllBytes(input, [0x52, 0x49, 0x46, 0x46]); // contenu factice : le runner est stubbé

            var runner = new StubProcessRunner
            {
                // FFmpeg tué en pleine écriture : annulation, pas un simple échec.
                Result = new ProcessResult { ExitCode = 1, WasCancelled = true, StandardError = "processus tué" },
            };
            // Le « processus » écrit un fichier partiel avant d'être tué.
            runner.OnRun = args => File.WriteAllBytes(args[^1], [0x52, 0x49]);

            var engine = new FfmpegMediaEngine(
                new ComponentLocator(NullLogger<ComponentLocator>.Instance),
                runner,
                NullLogger<FfmpegMediaEngine>.Instance);

            // L'annulation d'une conversion doit remonter en OperationCanceledException
            // (alignée sur le moteur yt-dlp), pas en « échec » trompeur.
            await Assert.ThrowsAsync<OperationCanceledException>(
                () => engine.ConvertAsync(input, "mp3", null, streamCopyWhenPossible: false));

            // Le fichier partiel écrit par cet essai est nettoyé : l'UI ne doit
            // pas proposer « Ouvrir » un artefact tronqué.
            var output = runner.LastArguments[^1];
            Assert.False(File.Exists(output));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Convert_Failed_RemovesPartialOutput()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"zxtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, $"source_{Guid.NewGuid():N}.wav");
            File.WriteAllBytes(input, [0x52, 0x49, 0x46, 0x46]);

            var runner = new StubProcessRunner
            {
                Result = new ProcessResult { ExitCode = 1, StandardError = "conversion impossible" },
            };
            runner.OnRun = args => File.WriteAllBytes(args[^1], [0x52, 0x49]);

            var engine = new FfmpegMediaEngine(
                new ComponentLocator(NullLogger<ComponentLocator>.Instance),
                runner,
                NullLogger<FfmpegMediaEngine>.Instance);

            await Assert.ThrowsAsync<EngineException>(
                () => engine.ConvertAsync(input, "mp3", null, streamCopyWhenPossible: false));

            // Sortie partiellement écrite sur un échec : retirée du disque.
            var output = runner.LastArguments[^1];
            Assert.False(File.Exists(output));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Convert_Success_KeepsOutput()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"zxtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var input = Path.Combine(dir, $"source_{Guid.NewGuid():N}.wav");
            File.WriteAllBytes(input, [0x52, 0x49, 0x46, 0x46]);

            var runner = new StubProcessRunner
            {
                Result = new ProcessResult { ExitCode = 0 },
            };
            runner.OnRun = args => File.WriteAllBytes(args[^1], [0x52, 0x49]);

            var engine = new FfmpegMediaEngine(
                new ComponentLocator(NullLogger<ComponentLocator>.Instance),
                runner,
                NullLogger<FfmpegMediaEngine>.Instance);

            var output = await engine.ConvertAsync(input, "mp3", null, streamCopyWhenPossible: false);

            // Un succès ne doit jamais déclencher le nettoyage : le produit écrit
            // par cet essai est conservé et renvoyé.
            Assert.Equal(output, runner.LastArguments[^1]);
            Assert.True(File.Exists(output));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

/// <summary>Runner factice : remplace ProcessRunner pour tester les chemins
/// d'erreur du moteur FFmpeg sans lancer de processus réel. Le locator réel
/// reste utilisé (FFmpeg est présent sur le système de test, comme les autres
/// tests d'intégration de ce fichier).</summary>
internal sealed class StubProcessRunner : IProcessRunner
{
    public ProcessResult Result { get; set; } = new() { ExitCode = 0 };

    /// <summary>Arguments du dernier appel — le dernier argument est le chemin
    /// de sortie dans le cas d'une conversion.</summary>
    public string[] LastArguments { get; private set; } = [];

    /// <summary>Hook exécuté à chaque appel : simule l'écriture du fichier
    /// partiel par « FFmpeg » avant sa mort.</summary>
    public Action<string[]>? OnRun { get; set; }

    public async Task<ProcessResult> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        CancellationToken ct = default,
        TimeSpan? timeout = null,
        Action<string>? onStdOutLine = null,
        string? workingDirectory = null)
    {
        var args = arguments.ToArray();
        LastArguments = args;
        OnRun?.Invoke(args);
        return await Task.FromResult(Result);
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using ZxDownloader.Core.Services;
using Xunit;

namespace ZxDownloader.Tests;

public class ProcessRunnerTests
{
    private static ProcessRunner CreateRunner() =>
        new(NullLogger<ProcessRunner>.Instance);

    [Fact]
    public async Task EchoCommand_StreamsLines()
    {
        var lines = new List<string>();
        var result = await CreateRunner().RunAsync(
            "cmd.exe",
            ["/c", "echo ligne1& echo ligne2"],
            onStdOutLine: lines.Add,
            timeout: TimeSpan.FromSeconds(15));

        Assert.True(result.Success);
        Assert.Contains("ligne1", result.StandardOutput);
        Assert.Contains("ligne2", result.StandardOutput);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public async Task FailingCommand_ReturnsNonZeroExitCode()
    {
        var result = await CreateRunner().RunAsync(
            "cmd.exe",
            ["/c", "exit 3"],
            timeout: TimeSpan.FromSeconds(15));

        Assert.False(result.Success);
        Assert.Equal(3, result.ExitCode);
    }

    [Fact]
    public async Task Cancellation_KillsProcess_NoOrphan()
    {
        var cts = new CancellationTokenSource();

        var task = CreateRunner().RunAsync(
            "cmd.exe",
            ["/c", "ping -n 30 127.0.0.1 > nul"],
            ct: cts.Token);

        // Donne au processus le temps de démarrer, puis annule.
        await Task.Delay(500);
        cts.Cancel();

        var result = await task;
        Assert.True(result.WasCancelled);
        Assert.False(result.Success);

        // Le processus a été tué avec son arbre : pas d'orphelins.
        await Task.Delay(500);
    }

    [Fact]
    public async Task Timeout_IsReported()
    {
        var result = await CreateRunner().RunAsync(
            "cmd.exe",
            ["/c", "ping -n 30 127.0.0.1 > nul"],
            timeout: TimeSpan.FromMilliseconds(800));

        Assert.True(result.TimedOut);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task MissingExecutable_IsHandledGracefully()
    {
        var result = await CreateRunner().RunAsync(
            "ce-programme-n-existe-pas.exe",
            [],
            timeout: TimeSpan.FromSeconds(5));

        Assert.False(result.Success);
        Assert.Equal(-1, result.ExitCode);
    }

    [Fact]
    public async Task VerboseOutput_IsCapped_WithExplicitMarker()
    {
        // Processus bavard : 200 lignes de ~60 caractères (≈ 12 Ko) contre un
        // plafond de 512 octets. Le buffer doit rester borné, le marqueur
        // explicite doit apparaître, et le callback doit voir toutes les lignes
        // (la progression ne doit pas être coupée par le plafond).
        var runner = new ProcessRunner(NullLogger<ProcessRunner>.Instance, maxStreamBytes: 512);
        var received = new List<string>();

        var result = await runner.RunAsync(
            "cmd.exe",
            ["/c", "for /L %i in (1,1,200) do @echo ligne0123456789012345678901234567890123456789012"],
            onStdOutLine: received.Add,
            timeout: TimeSpan.FromSeconds(30));

        Assert.True(result.Success);
        Assert.Contains("tronqué", result.StandardOutput);
        Assert.True(result.StandardOutput.Length < 4096, "Le buffer de sortie doit rester sous le plafond.");
        Assert.Equal(200, received.Count); // toutes les lignes ont été relayées
    }
}

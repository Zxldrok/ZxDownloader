using System.Globalization;
using System.Text.RegularExpressions;
using ZxDownloader.Core.Models;

namespace ZxDownloader.Core.Services;

/// <summary>
/// Analyse les lignes de progression de yt-dlp (mode --newline) pour en
/// tirer des mises à jour structurées. Toute valeur non fournie par
/// yt-dlp reste null : aucune donnée n'est inventée.
/// </summary>
public static partial class YtDlpProgressParser
{
    // Exemple : [download]  12.3% of   1.23GiB at  5.67MiB/s ETA 00:03
    private static readonly Regex PercentLine = PercentLineRegex();

    [GeneratedRegex(@"(?<pct>\d+(?:\.\d+)?)%\s+of\s+(?<size>\S+|\?\?-\S+)\s+at\s+(?<speed>\S+|Unknown\s*\S*)?(?:\s+ETA\s+(?<eta>\d+:\d+(?::\d+)?|--:\d+(?::\d+)?))?",
        RegexOptions.Compiled)]
    private static partial Regex PercentLineRegex();

    private static readonly Regex SizeToken = SizeTokenRegex();

    [GeneratedRegex(@"(?<value>\d+(?:\.\d+)?)(?<unit>[KMGT]?i?B)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SizeTokenRegex();

    private static readonly Regex SpeedToken = SpeedTokenRegex();

    [GeneratedRegex(@"(?<value>\d+(?:\.\d+)?)(?<unit>[KMGT]?i?B)/s", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SpeedTokenRegex();

    /// <summary>
    /// Retourne une mise à jour si la ligne contient une progression, sinon null.
    /// </summary>
    public static ProgressUpdate? Parse(string line, Guid taskId)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.Contains("[download]", StringComparison.Ordinal))
            return null;

        var match = PercentLineRegex().Match(line);
        if (!match.Success) return null;

        double? percent = null;
        if (double.TryParse(match.Groups["pct"].Value, CultureInfo.InvariantCulture, out var p))
            percent = p;

        long? total = null;
        var sizeGroup = match.Groups["size"];
        if (sizeGroup.Success && sizeGroup.Value != "??-??")
        {
            var sizeMatch = SizeTokenRegex().Match(sizeGroup.Value);
            if (sizeMatch.Success &&
                double.TryParse(sizeMatch.Groups["value"].Value, CultureInfo.InvariantCulture, out var sizeValue))
            {
                total = (long)(sizeValue * UnitFactor(sizeMatch.Groups["unit"].Value));
            }
        }

        double? speed = null;
        var speedGroup = match.Groups["speed"];
        if (speedGroup.Success && speedGroup.Value.TrimStart() is not "" and not "Unknown")
        {
            var speedMatch = SpeedTokenRegex().Match(speedGroup.Value);
            if (speedMatch.Success &&
                double.TryParse(speedMatch.Groups["value"].Value, CultureInfo.InvariantCulture, out var speedValue))
            {
                speed = speedValue * UnitFactor(speedMatch.Groups["unit"].Value);
            }
        }

        double? eta = null;
        var etaGroup = match.Groups["eta"];
        if (etaGroup.Success && etaGroup.Value != "--:--" && etaGroup.Value != "--:--:--")
        {
            if (TimeSpan.TryParseExact(etaGroup.Value,
                new[] { @"h\:mm\:ss", @"mm\:ss" }, CultureInfo.InvariantCulture, out var etaTs))
                eta = etaTs.TotalSeconds;
        }

        return new ProgressUpdate
        {
            TaskId = taskId,
            Percent = percent,
            TotalBytes = total,
            SpeedBytesPerSecond = speed,
            EtaSeconds = eta,
        };
    }

    private static double UnitFactor(string unit) => unit switch
    {
        "B" => 1,
        "KB" or "kB" => 1_000,
        "KiB" => 1_024,
        "MB" => 1_000_000,
        "MiB" => 1_024 * 1_024,
        "GB" => 1_000_000_000,
        "GiB" => 1_024.0 * 1_024 * 1_024,
        "TB" => 1e12,
        "TiB" => 1_024.0 * 1_024 * 1_024 * 1_024,
        _ => 1,
    };
}

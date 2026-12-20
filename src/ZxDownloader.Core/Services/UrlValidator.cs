using System.Text.RegularExpressions;

namespace ZxDownloader.Core.Services;

/// <summary>
/// Validation et normalisation des URLs avant analyse/téléchargement.
/// Les erreurs utilisateur sont formulées en français ; les détails
/// techniques restent dans les logs.
/// </summary>
public static partial class UrlValidator
{
    private static readonly Regex HttpUrlPattern = HttpUrlRegex();

    [GeneratedRegex(@"^https?://[^\s/$.?#].[^\s]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex HttpUrlRegex();

    public static bool IsHttpUrl(string? input) =>
        !string.IsNullOrWhiteSpace(input) && HttpUrlPattern.IsMatch(input.Trim());

    /// <summary>
    /// Retourne null si l'URL est valide, sinon un message d'erreur en français.
    /// </summary>
    public static string? Validate(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return "Veuillez saisir une URL à télécharger.";

        var trimmed = input.Trim();
        if (!IsHttpUrl(trimmed))
            return "L'URL saisie n'est pas valide. Elle doit commencer par http:// ou https://.";

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return "L'URL saisie est malformée et ne peut pas être analysée.";

        return null;
    }

    /// <summary>
    /// Détecte une ou plusieurs URLs dans un texte collé (une par ligne,
    /// ou séparées par des espaces si plusieurs sont présentes).
    /// </summary>
    public static IReadOnlyList<string> ExtractUrls(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        var candidates = text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Trim())
            // Pré-filtre : la ligne doit contenir un schéma http(s), mais la
            // URL peut être précédée d'un texte (« voici ma vidéo : https://… »).
            .Where(l => l.Contains("http://", StringComparison.OrdinalIgnoreCase)
                     || l.Contains("https://", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Une ligne peut contenir plusieurs URLs séparées par des espaces.
        var result = new List<string>();
        foreach (var line in candidates)
        {
            var matches = HttpUrlMatches().Matches(line);
            foreach (Match m in matches)
                result.Add(m.Value);
        }
        return result.Distinct().ToList();
    }

    [GeneratedRegex(@"https?://[^\s<>""|]+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex HttpUrlMatches();
}

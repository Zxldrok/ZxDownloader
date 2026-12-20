namespace ZxDownloader.Core;

/// <summary>
/// Erreur du moteur externe (dépendance manquante, échec yt-dlp/FFmpeg…).
/// Le message est formulé pour l'utilisateur ; le détail technique est
/// disponible dans ProprieteTechnique et journalisé.
/// </summary>
public sealed class EngineException : Exception
{
    public string? ProprieteTechnique { get; }

    public EngineException(string messageUser, string? technical = null, Exception? inner = null)
        : base(messageUser, inner)
    {
        ProprieteTechnique = technical ?? messageUser;
    }
}

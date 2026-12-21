namespace ZxDownloader.Persistence;

/// <summary>
/// Mise en quarantaine d'une base SQLite corrompue ou illisible : le fichier
/// (et ses companions -wal/-shm) est renommé avec un suffixe horodaté au lieu
/// d'être supprimé. L'application peut alors recréer une base vierge et
/// démarrer normalement, tout en conservant une copie du fichier corrompu
/// récupérable manuellement par l'utilisateur.
/// </summary>
internal static class SqliteFileRecovery
{
    /// <summary>Un fichier SQLite valide commence par la signature
    /// « SQLite format 3\0 ». Vérifier cette signature avant d'ouvrir une
    /// connexion évite de laisser un handle natif sur un fichier évidemment
    /// illisible : la mise en quarantaine réussit alors sans verrou. La lecture
    /// est partagée et ne bloque pas un autre processus tenant le fichier.
    /// Un fichier absent est « valide » : il sera créé proprement.</summary>
    public static bool HasValidSqliteHeader(string databasePath)
    {
        if (!File.Exists(databasePath))
            return true;

        try
        {
            var signature = "SQLite format 3\0"u8.ToArray();
            // FileShare.ReadWrite : la lecture partagée doit réussir même si
            // une connexion SQLite tient déjà le fichier en lecture-écriture
            // (sinon violation de partage sur les tests de réouverture).
            using var stream = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var header = new byte[signature.Length];
            return stream.Read(header, 0, signature.Length) == signature.Length
                && header.AsSpan().SequenceEqual(signature);
        }
        catch (IOException)
        {
            // Fichier indisponible en lecture partagée (autre instance, verrou
            // exclusif) : on ne peut pas juger la signature — on laisse
            // Initialize() tenter l'ouverture normale et décider.
            return true;
        }
    }

    public static void Quarantine(string databasePath)
    {
        // La connexion SQLite en échec peut laisser un handle natif ouvert
        // jusqu'à sa finalisation : on force la libération avant de renommer,
        // sinon le fichier reste verrouillé (« utilisé par un autre processus »).
        // Ce chemin est rare (seulement sur base corrompue) : le coût est acceptable.
        GC.Collect();
        GC.WaitForPendingFinalizers();

        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var candidate = databasePath + suffix;
            if (!File.Exists(candidate))
                continue;

            var target = candidate + $".corrupt-{stamp}";
            IOException? lastError = null;
            for (var attempt = 1; attempt <= 5; attempt++)
            {
                try
                {
                    File.Move(candidate, target);
                    lastError = null;
                    break;
                }
                catch (IOException ex)
                {
                    // Verrou transitoire (antivirus, indexation, handle en cours
                    // de libération) : quelques tentatives espacées avant de renoncer.
                    lastError = ex;
                    Thread.Sleep(200);
                }
            }

            if (lastError is not null)
                // Verrou persistant après une seconde de tentatives : on propage
                // plutôt que de continuer silencieusement avec une base corrompue.
                throw lastError;
        }
    }
}
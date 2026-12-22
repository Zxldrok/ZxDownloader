namespace ZxDownloader.Core.Services;

/// <summary>
/// Création de raccourcis Windows (.lnk) via le COM « WScript.Shell » en
/// late-binding (Type.GetTypeFromProgID + Activator.CreateInstance + dynamic) :
/// aucune dépendance externe, et le composant n'est résolu qu'à l'exécution.
/// Opération idempotente : un raccourci déjà présent est un succès. La cible
/// doit exister, sinon false. Toute échec COM/IO est capturé : la méthode ne
/// propage jamais d'exception (un raccourci manquant ne doit pas bloquer le
/// premier lancement de l'application).
/// </summary>
public sealed class ShortcutService
{
    /// <summary>
    /// Tente de créer le raccourci `shortcutPath` pointant vers `targetPath`
    /// avec la description `description`.
    /// Retourne true si le raccourci existe après l'appel (créé ou déjà présent),
    /// false sinon (cible absente, échec COM ou IO). Ne propage jamais d'exception.
    /// </summary>
    /// <param name="shortcutPath">Chemin complet du fichier .lnk à créer.</param>
    /// <param name="targetPath">Chemin complet de la cible du raccourci (doit exister).</param>
    /// <param name="description">Texte descriptif du raccourci.</param>
    public bool TryCreate(string shortcutPath, string targetPath, string description)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(shortcutPath) || string.IsNullOrWhiteSpace(targetPath))
                return false;

            // Cible absente : le raccourci serait cassé — refus propre.
            if (!File.Exists(targetPath))
                return false;

            // Idempotence : raccourci déjà présent → succès sans réécriture.
            if (File.Exists(shortcutPath))
                return true;

            var directory = Path.GetDirectoryName(shortcutPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            // COM en late-binding : WScript.Shell n'est pas typé à la compilation,
            // résolu via le ProgID puis utilisé en dynamic. Le ProgID est une notion
            // Windows : hors Windows, l'échec est propre (false), sans exception.
            if (!OperatingSystem.IsWindows())
                return false;

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
                return false; // COM indisponible : échec silencieux

            object? shell = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                if (shell is null)
                    return false;

                dynamic dynamicShell = shell;
                dynamic shortcut = dynamicShell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = targetPath;
                if (!string.IsNullOrWhiteSpace(description))
                    shortcut.Description = description;
                shortcut.Save();

                // Le Save() a écrit le fichier : on vérifie le résultat.
                return File.Exists(shortcutPath);
            }
            finally
            {
                // Libération du RCW COM (WshShell implémente IDisposable) ;
                // best-effort : un échec de disposal ne doit pas remonter.
                try { (shell as IDisposable)?.Dispose(); }
                catch (Exception) { }
            }
        }
        catch (Exception)
        {
            // Toute échec COM/IO : false, jamais d'exception propagée.
            return false;
        }
    }
}

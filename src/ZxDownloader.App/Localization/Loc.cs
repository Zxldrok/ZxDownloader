namespace ZxDownloader.App.Localization;

/// <summary>
/// Localisation centralisée. Français par défaut ; anglais disponible.
/// Les chaînes sont utilisées par les ViewModels et reliées aux vues.
/// </summary>
public static class Loc
{
    private static string _language = "fr";

    public static string Language
    {
        get => _language;
        set
        {
            _language = value switch
            {
                "en" => "en",
                _ => "fr",
            };
        }
    }

    private static readonly Dictionary<string, string> French = new()
    {
        ["nav_download"] = "Télécharger",
        ["nav_queue"] = "File d'attente",
        ["nav_history"] = "Historique",
        ["nav_settings"] = "Paramètres",

        // Pied de barre latérale : bloc d'état permanent (activité + composants).
        ["sidebar_activity"] = "Activité",
        ["sidebar_components"] = "Composants",
        ["sidebar_running"] = "{0} en cours",
        ["sidebar_queued"] = "{0} en file",
        ["sidebar_done"] = "{0} terminés",

        // Installation automatique des composants au premier lancement.
        ["setup_missing_title"] = "Composants requis manquants",
        ["setup_missing_body"] = "yt-dlp et/ou FFmpeg ne sont pas détectés sur ce système. L'application peut les télécharger et installer automatiquement depuis leurs sources officielles.",
        ["setup_component_line"] = "{0} — environ {1} Mo",
        ["setup_install_button"] = "Installer automatiquement",
        ["setup_later_button"] = "Plus tard",
        ["setup_progress_title"] = "Installation des composants…",
        ["setup_cancel_button"] = "Annuler l'installation",
        ["setup_phase_download"] = "Téléchargement de {0}…",
        ["setup_phase_extract"] = "Extraction de {0}…",
        ["setup_phase_verify"] = "Vérification de {0}…",
        ["setup_success_title"] = "Composants installés",
        ["setup_success_body"] = "yt-dlp et FFmpeg sont prêts à l'emploi. Vous pouvez maintenant analyser et télécharger des médias.",
        ["setup_error_title"] = "Échec de l'installation des composants",
        ["setup_retry_button"] = "Réessayer",
        ["setup_close_button"] = "Fermer",

        // Assistant d'installation du premier lancement (fenêtre dédiée, même
        // thème sombre que l'application).
        ["wizard_title"] = "Installation de ZX Downloader",
        ["wizard_intro"] = "La première exécution configure l'application : téléchargement des composants externes requis (yt-dlp et FFmpeg) depuis leurs sources officielles, puis création du raccourci Bureau.",
        ["wizard_shortcut_step"] = "Création du raccourci Bureau…",
        ["wizard_launch_button"] = "Ouvrir ZX Downloader",

        ["download_section"] = "Télécharger un média",
        ["url_label"] = "URL du média",
        ["url_placeholder"] = "Collez l'URL ici (plusieurs URLs possible, une par ligne)",
        ["analyze_button"] = "Analyser",
        ["analyze_running"] = "Analyse en cours…",
        ["url_invalid"] = "Veuillez saisir une URL valide.",
        ["quality_best"] = "Meilleure qualité",
        ["quality_video_only"] = "Vidéo seule",
        ["quality_audio_only"] = "Audio seule",
        ["no_result"] = "Aucun résultat pour l'instant.",
        ["title_label"] = "Titre",
        ["channel_label"] = "Chaîne",
        ["duration_label"] = "Durée",
        ["format_label"] = "Qualité",
        ["container_label"] = "Conteneur",
        ["destination_label"] = "Dossier de destination",
        ["browse_button"] = "Parcourir…",
        ["start_button"] = "Télécharger",
        ["download_started"] = "Téléchargement ajouté à la file d'attente.",
        ["playlist_detected"] = "Liste de lecture détectée",
        ["playlist_items"] = "éléments",
        ["select_all"] = "Tout sélectionner",
        ["no_items_selected"] = "Aucun élément sélectionné.",
        ["playlist_items_without_url"] = "Aucun élément de la liste ne dispose d'une URL exploitable. Rien n'a été mis en file d'attente.",
        ["playlist_items_skipped_no_url"] = "{0} élément(s) de la liste n'ont pas d'URL exploitable et ont été ignorés.",

        ["kind_video"] = "Vidéo",
        ["kind_audio"] = "Audio",
        ["kind_conversion"] = "Conversion",
        ["queue_section"] = "File d'attente",
        ["queue_empty"] = "La file d'attente est vide.",
        ["status_queued"] = "En attente",
        ["status_downloading"] = "Téléchargement",
        ["status_paused"] = "En pause",
        ["status_completed"] = "Terminé",
        ["status_failed"] = "Échoué",
        ["status_cancelled"] = "Annulé",
        ["status_analyzing"] = "Analyse",
        ["pause_button"] = "Pause",
        ["resume_button"] = "Reprendre",
        ["cancel_button"] = "Annuler",
        ["retry_button"] = "Réessayer",
        ["remove_button"] = "Retirer",
        ["open_file_button"] = "Ouvrir le fichier",
        ["open_folder_button"] = "Ouvrir le dossier",
        ["progress_unknown"] = "Progression : inconnue",

        ["history_section"] = "Historique des téléchargements",
        ["history_empty"] = "Aucun téléchargement dans l'historique.",
        ["history_no_results"] = "Aucun résultat pour cette recherche ou ce filtre.",
        ["search_placeholder"] = "Rechercher dans l'historique…",
        ["filter_all"] = "Tous",
        ["filter_completed"] = "Terminés",
        ["filter_failed"] = "Échoués",
        ["completed_at"] = "Terminé le",

        ["settings_section"] = "Paramètres",
        ["settings_general"] = "Général",
        ["settings_downloads"] = "Téléchargements",
        ["settings_components"] = "Composants",
        ["setting_language"] = "Langue",
        ["setting_notifications"] = "Notifications",
        ["setting_clipboard"] = "Détection automatique du presse-papiers",
        ["setting_destination"] = "Dossier de destination",
        ["setting_max_concurrent"] = "Téléchargements simultanés (max.)",
        ["setting_preferred_quality"] = "Qualité vidéo préférée",
        ["setting_default_video_format"] = "Conteneur vidéo par défaut",
        ["setting_default_audio_format"] = "Format audio par défaut",
        ["setting_speed_limit"] = "Limite de vitesse (Ko/s, vide = illimité)",
        ["component_ytdlp"] = "yt-dlp",
        ["component_ffmpeg"] = "FFmpeg",
        ["component_missing"] = "Non détecté — configurez le chemin dans un dossier personnalisé.",
        ["component_version"] = "Version",
        ["component_check_button"] = "Vérifier les mises à jour",
        ["component_up_to_date"] = "Les composants sont à jour.",
        ["component_update_available"] = "Une mise à jour est disponible.",
        ["component_update_button"] = "Mettre à jour",
        ["diagnostics_button"] = "Ouvrir les informations de diagnostic",
        ["settings_saved"] = "Paramètres enregistrés.",
        ["save_button"] = "Enregistrer",
        ["paste_button"] = "Coller",
        ["clipboard_detected_title"] = "Lien détecté dans le presse-papiers",
        ["clipboard_download_button"] = "Télécharger",
        ["clipboard_ignore_button"] = "Ignorer",
        ["clipboard_download_started"] = "Lien ajouté à la file d'attente.",

        ["error_generic"] = "Une erreur est survenue. Consultez les logs pour le détail technique.",
        ["dialog_close"] = "Fermer",
        ["conversion_section"] = "Conversion",
        ["conversion_button"] = "Convertir",
        ["conversion_target"] = "Format cible",
        ["conversion_audio_bitrate"] = "Débit audio",
        ["conversion_note"] = "La conversion ne améliore pas la qualité du source : elle change uniquement le conteneur ou le codec.",
        ["conversion_running"] = "Conversion en cours…",

        // Confirmations des actions destructives (retrait / annulation d'une tâche).
        ["confirm_button"] = "Confirmer",
        ["confirm_cancel_title"] = "Annuler le téléchargement ?",
        ["confirm_cancel_message"] = "Le téléchargement en cours sera stoppé. Le fichier partiel est conservé : « Réessayer » permet de le reprendre.",
        ["confirm_remove_title"] = "Retirer cette tâche ?",
        ["confirm_remove_message"] = "La tâche et son enregistrement dans l'historique seront supprimés définitivement.",
    };

    private static readonly Dictionary<string, string> English = new()
    {
        ["nav_download"] = "Download",
        ["nav_queue"] = "Queue",
        ["nav_history"] = "History",
        ["nav_settings"] = "Settings",

        // Sidebar footer: permanent status block (activity + components).
        ["sidebar_activity"] = "Activity",
        ["sidebar_components"] = "Components",
        ["sidebar_running"] = "{0} running",
        ["sidebar_queued"] = "{0} in queue",
        ["sidebar_done"] = "{0} completed",

        // Automatic component installation on first launch.
        ["setup_missing_title"] = "Required components missing",
        ["setup_missing_body"] = "yt-dlp and/or FFmpeg were not found on this system. The app can download and install them automatically from their official sources.",
        ["setup_component_line"] = "{0} — about {1} MB",
        ["setup_install_button"] = "Install automatically",
        ["setup_later_button"] = "Later",
        ["setup_progress_title"] = "Installing components…",
        ["setup_cancel_button"] = "Cancel installation",
        ["setup_phase_download"] = "Downloading {0}…",
        ["setup_phase_extract"] = "Extracting {0}…",
        ["setup_phase_verify"] = "Verifying {0}…",
        ["setup_success_title"] = "Components installed",
        ["setup_success_body"] = "yt-dlp and FFmpeg are ready to use. You can now analyze and download media.",
        ["setup_error_title"] = "Component installation failed",
        ["setup_retry_button"] = "Retry",
        ["setup_close_button"] = "Close",

        // First-launch setup wizard (dedicated window, same dark theme).
        ["wizard_title"] = "Setting up ZX Downloader",
        ["wizard_intro"] = "The first run configures the app: downloading the required external components (yt-dlp and FFmpeg) from their official sources, then creating the desktop shortcut.",
        ["wizard_shortcut_step"] = "Creating the desktop shortcut…",
        ["wizard_launch_button"] = "Open ZX Downloader",

        ["download_section"] = "Download a media",
        ["url_label"] = "Media URL",
        ["url_placeholder"] = "Paste the URL here (multiple URLs allowed, one per line)",
        ["analyze_button"] = "Analyze",
        ["analyze_running"] = "Analyzing…",
        ["url_invalid"] = "Please enter a valid URL.",
        ["quality_best"] = "Best quality",
        ["quality_video_only"] = "Video only",
        ["quality_audio_only"] = "Audio only",
        ["no_result"] = "No result yet.",
        ["title_label"] = "Title",
        ["channel_label"] = "Channel",
        ["duration_label"] = "Duration",
        ["format_label"] = "Quality",
        ["container_label"] = "Container",
        ["destination_label"] = "Destination folder",
        ["browse_button"] = "Browse…",
        ["start_button"] = "Download",
        ["download_started"] = "Download added to the queue.",
        ["playlist_detected"] = "Playlist detected",
        ["playlist_items"] = "items",
        ["select_all"] = "Select all",
        ["no_items_selected"] = "No item selected.",
        ["playlist_items_without_url"] = "No playlist item has a usable URL. Nothing was queued.",
        ["playlist_items_skipped_no_url"] = "{0} playlist item(s) had no usable URL and were skipped.",

        ["kind_video"] = "Video",
        ["kind_audio"] = "Audio",
        ["kind_conversion"] = "Conversion",
        ["queue_section"] = "Queue",
        ["queue_empty"] = "The queue is empty.",
        ["status_queued"] = "Queued",
        ["status_downloading"] = "Downloading",
        ["status_paused"] = "Paused",
        ["status_completed"] = "Completed",
        ["status_failed"] = "Failed",
        ["status_cancelled"] = "Cancelled",
        ["status_analyzing"] = "Analyzing",
        ["pause_button"] = "Pause",
        ["resume_button"] = "Resume",
        ["cancel_button"] = "Cancel",
        ["retry_button"] = "Retry",
        ["remove_button"] = "Remove",
        ["open_file_button"] = "Open file",
        ["open_folder_button"] = "Open folder",
        ["progress_unknown"] = "Progress: unknown",

        ["history_section"] = "Download history",
        ["history_empty"] = "No downloads in history.",
        ["history_no_results"] = "No result for this search or filter.",
        ["search_placeholder"] = "Search history…",
        ["filter_all"] = "All",
        ["filter_completed"] = "Completed",
        ["filter_failed"] = "Failed",
        ["completed_at"] = "Completed on",

        ["settings_section"] = "Settings",
        ["settings_general"] = "General",
        ["settings_downloads"] = "Downloads",
        ["settings_components"] = "Components",
        ["setting_language"] = "Language",
        ["setting_notifications"] = "Notifications",
        ["setting_clipboard"] = "Automatic clipboard detection",
        ["setting_destination"] = "Destination folder",
        ["setting_max_concurrent"] = "Concurrent downloads (max)",
        ["setting_preferred_quality"] = "Preferred video quality",
        ["setting_default_video_format"] = "Default video container",
        ["setting_default_audio_format"] = "Default audio format",
        ["setting_speed_limit"] = "Speed limit (KB/s, empty = unlimited)",
        ["component_ytdlp"] = "yt-dlp",
        ["component_ffmpeg"] = "FFmpeg",
        ["component_missing"] = "Not detected — configure a custom folder.",
        ["component_version"] = "Version",
        ["component_check_button"] = "Check for updates",
        ["component_up_to_date"] = "Components are up to date.",
        ["component_update_available"] = "An update is available.",
        ["component_update_button"] = "Update",
        ["diagnostics_button"] = "Open diagnostic information",
        ["settings_saved"] = "Settings saved.",
        ["save_button"] = "Save",
        ["paste_button"] = "Paste",
        ["clipboard_detected_title"] = "Link detected in the clipboard",
        ["clipboard_download_button"] = "Download",
        ["clipboard_ignore_button"] = "Ignore",
        ["clipboard_download_started"] = "Link added to the download queue.",

        ["error_generic"] = "An error occurred. Check the logs for technical details.",
        ["dialog_close"] = "Close",
        ["conversion_section"] = "Conversion",
        ["conversion_button"] = "Convert",
        ["conversion_target"] = "Target format",
        ["conversion_audio_bitrate"] = "Audio bitrate",
        ["conversion_note"] = "Conversion does not improve source quality: it only changes container or codec.",
        ["conversion_running"] = "Converting…",

        // Confirmations for destructive actions (remove / cancel a task).
        ["confirm_button"] = "Confirm",
        ["confirm_cancel_title"] = "Cancel this download?",
        ["confirm_cancel_message"] = "The download in progress will be stopped. The partial file is kept: \"Retry\" lets you resume it.",
        ["confirm_remove_title"] = "Remove this task?",
        ["confirm_remove_message"] = "The task and its history record will be permanently deleted.",
    };

    public static string Get(string key)
    {
        var table = Language == "en" ? English : French;
        return table.TryGetValue(key, out var value) ? value : key;
    }
}

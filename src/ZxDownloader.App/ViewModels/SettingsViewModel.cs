using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZxDownloader.App.Localization;
using ZxDownloader.App.Services;
using ZxDownloader.Core;
using ZxDownloader.Core.Services;
using ZxDownloader.DownloadEngine;

namespace ZxDownloader.App.ViewModels;

/// <summary>
/// Paramètres persistés (SQLite) : général, téléchargements, composants.
/// Les changements sont appliqués immédiatement et survivent aux redémarrages.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsStore _settings;
    private readonly DownloadManager _manager;
    private readonly ClipboardMonitorService _clipboard;
    private readonly YtDlpDownloadEngine _engine;
    private readonly IMediaEngine _mediaEngine;

    public event Action<string>? LanguageChanged;
    public event Action<bool>? ClipboardChanged;

    [ObservableProperty]
    private string? _statusMessageText;

    // x:Bind ne sait pas convertir une chaîne en Visibility : booléens dérivés.
    [ObservableProperty]
    private bool _hasStatusText;

    partial void OnStatusMessageTextChanged(string? value) => HasStatusText = value is not null;

    public string SectionTitle => Loc.Get("settings_section");
    public string GeneralLabel => Loc.Get("settings_general");
    public string DownloadsLabel => Loc.Get("settings_downloads");
    public string ComponentsLabel => Loc.Get("settings_components");
    public string LanguageSettingLabel => Loc.Get("setting_language");

    public string NotificationsSettingLabel => Loc.Get("setting_notifications");
    public string ClipboardSettingLabel => Loc.Get("setting_clipboard");
    public string DestinationSettingLabel => Loc.Get("setting_destination");
    public string BrowseLabel => Loc.Get("browse_button");
    public string MaxConcurrentSettingLabel => Loc.Get("setting_max_concurrent");
    public string PreferredQualitySettingLabel => Loc.Get("setting_preferred_quality");
    public string DefaultVideoSettingLabel => Loc.Get("setting_default_video_format");
    public string DefaultAudioSettingLabel => Loc.Get("setting_default_audio_format");
    public string SpeedLimitSettingLabel => Loc.Get("setting_speed_limit");
    public string SaveLabel => Loc.Get("save_button");
    public string CheckUpdatesLabel => Loc.Get("component_check_button");
    public string UpdateLabel => Loc.Get("component_update_button");
    public string DiagnosticsLabel => Loc.Get("diagnostics_button");
    public string YtDlpLabel => Loc.Get("component_ytdlp");
    public string FfmpegLabel => Loc.Get("component_ffmpeg");
    public string ConversionNoteLabel => Loc.Get("conversion_note");

    public IReadOnlyList<string> LanguageOptions { get; } = ["Français", "English"];

    public IReadOnlyList<string> QualityOptions { get; } =
    ["144p", "240p", "360p", "480p", "720p", "1080p", "1440p", "2160p", "4320p"];
    public IReadOnlyList<string> VideoContainers { get; } = ["mp4", "mkv", "webm", "mov"];
    public IReadOnlyList<string> AudioFormats { get; } = ["mp3", "m4a", "flac", "wav", "opus"];

    // Général
    [ObservableProperty]
    private string _language = "Français";



    [ObservableProperty]
    private bool _notificationsEnabled = true;

    [ObservableProperty]
    private bool _clipboardDetectionEnabled;

    // Téléchargements
    [ObservableProperty]
    private string _destinationFolder = string.Empty;

    [ObservableProperty]
    private int _maxConcurrent = 3;

    /// <summary>Relais double pour le NumberBox (valeur entière clampée).</summary>
    [ObservableProperty]
    private double _maxConcurrentValue = 3;

    partial void OnMaxConcurrentValueChanged(double value) =>
        MaxConcurrent = (int)Math.Clamp(value, 1, 8);

    partial void OnMaxConcurrentChanged(int value)
    {
        if (Math.Abs(MaxConcurrentValue - value) > 0.001)
            MaxConcurrentValue = value;
    }

    [ObservableProperty]
    private string _preferredQuality = "2160p";

    [ObservableProperty]
    private string _defaultVideoContainer = "mp4";

    [ObservableProperty]
    private string _defaultAudioFormat = "m4a";

    [ObservableProperty]
    private string _speedLimit = string.Empty;

    // Composants
    [ObservableProperty]
    private string _ytDlpVersion = Loc.Get("component_missing");

    [ObservableProperty]
    private string _ffmpegVersion = Loc.Get("component_missing");

    [ObservableProperty]
    private bool _updateAvailable;

    [ObservableProperty]
    private string _componentMessage = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _hasComponentMessage;

    [ObservableProperty]
    private bool _hasError;

    partial void OnComponentMessageChanged(string value) => HasComponentMessage = !string.IsNullOrEmpty(value);
    partial void OnErrorMessageChanged(string? value) => HasError = value is not null;

    public SettingsViewModel(ISettingsStore settings, DownloadManager manager,
        ClipboardMonitorService clipboard, YtDlpDownloadEngine engine, IMediaEngine mediaEngine)
    {
        _settings = settings;
        _manager = manager;
        _clipboard = clipboard;
        _engine = engine;
        _mediaEngine = mediaEngine;

        LoadFromStore();
        // Démarrage explicite du moniteur : l'assignation ci-dessus ne garantit
        // pas le déclenchement du partial de bascule selon la version du
        // générateur Mvvm ; Start() est idempotent, le double appel est sans
        // risque et la surveillance démarre dans tous les cas.
        if (ClipboardDetectionEnabled) _clipboard.Start();
        // Refresh détaché : la lecture des versions lance les binaires externes
        // (GetVersionAsync) et ne doit pas bloquer le fil d'appel du constructeur.
        _ = RefreshComponentInfoAsync();
    }

    private void LoadFromStore()
    {
        var language = _settings.GetValue("general.language", "fr");
        Language = language == "en" ? "English" : "Français";
        Loc.Language = language;



        NotificationsEnabled = _settings.GetValue("general.notifications", "true") == "true";
        ClipboardDetectionEnabled = _settings.GetValue("general.clipboard", "false") == "true";

        DestinationFolder = _settings.GetValue("downloads.destination",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));

        if (int.TryParse(_settings.GetValue("downloads.maxconcurrent"), out var max))
            MaxConcurrent = Math.Clamp(max, 1, 8);

        var quality = _settings.GetValue("downloads.preferredquality");
        if (!string.IsNullOrWhiteSpace(quality)) PreferredQuality = quality;

        var video = _settings.GetValue("downloads.defaultvideoformat");
        if (!string.IsNullOrWhiteSpace(video) && VideoContainers.Contains(video)) DefaultVideoContainer = video;

        var audio = _settings.GetValue("downloads.defaultaudioformat");
        if (!string.IsNullOrWhiteSpace(audio) && AudioFormats.Contains(audio)) DefaultAudioFormat = audio;

        SpeedLimit = _settings.GetValue("downloads.speedlimit", string.Empty);
    }

    private async Task RefreshComponentInfoAsync()
    {
        try
        {
            var yt = await _engine.GetVersionAsync().ConfigureAwait(false);
            YtDlpVersion = yt is null ? Loc.Get("component_missing") : $"{Loc.Get("component_version")} : {yt}";

            var ff = await _mediaEngine.GetVersionAsync().ConfigureAwait(false);
            FfmpegVersion = ff is null ? Loc.Get("component_missing") : $"{Loc.Get("component_version")} : {ff}";
        }
        catch (Exception ex)
        {
            // Refresh best-effort : l'UI garde les valeurs par défaut plutôt que
            // de propager une exception depuis le fire-and-forget du constructeur.
            AppServices.Current?.Logger.Warn($"Lecture des versions des composants échouée :: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void OnFolderChosen(string path) => DestinationFolder = path;

    [RelayCommand]
    private void Save()
    {
        try
        {
            _settings.SetValue("general.language", Language == "English" ? "en" : "fr");
            Loc.Language = Language == "English" ? "en" : "fr";
            LanguageChanged?.Invoke(Loc.Language);



            _settings.SetValue("general.notifications", NotificationsEnabled ? "true" : "false");
            _settings.SetValue("general.clipboard", ClipboardDetectionEnabled ? "true" : "false");
            ClipboardChanged?.Invoke(ClipboardDetectionEnabled);

            _settings.SetValue("downloads.destination", DestinationFolder);
            _settings.SetValue("downloads.maxconcurrent", MaxConcurrent.ToString());
            _settings.SetValue("downloads.preferredquality", PreferredQuality);
            _settings.SetValue("downloads.defaultvideoformat", DefaultVideoContainer);
            _settings.SetValue("downloads.defaultaudioformat", DefaultAudioFormat);
            _settings.SetValue("downloads.speedlimit", SpeedLimit.Trim());

            _manager.MaxConcurrent = Math.Clamp(MaxConcurrent, 1, 8);
            ApplySpeedLimit();

            ErrorMessage = null;
            StatusMessageText = Loc.Get("settings_saved");
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("error_generic");
            AppServices.Current?.Logger.Error("Échec de l'enregistrement des paramètres", ex);
        }
    }

    private void ApplySpeedLimit()
    {
        var raw = SpeedLimit.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            _engine.SpeedLimit = null;
            return;
        }
        // Saisie en Ko/s ; conversion au format yt-dlp (« 512K », « 5M »…).
        if (int.TryParse(raw, out var kbps) && kbps > 0)
            _engine.SpeedLimit = kbps >= 1024 ? $"{kbps / 1024}M" : $"{kbps}K";
        else
            _engine.SpeedLimit = raw; // valeur déjà au format yt-dlp
    }



    /// <summary>Les options « Général » sont persistées dès la bascule : inutile
    /// de cliquer sur Enregistrer pour qu'elles survivent au redémarrage.</summary>
    partial void OnNotificationsEnabledChanged(bool value) =>
        _settings.SetValue("general.notifications", value ? "true" : "false");

    partial void OnClipboardDetectionEnabledChanged(bool value)
    {
        _settings.SetValue("general.clipboard", value ? "true" : "false");
        if (value) _clipboard.Start();
        else _clipboard.Stop();
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        ErrorMessage = null;
        ComponentMessage = string.Empty;
        UpdateAvailable = false;

        try
        {
            using var http = new HttpClient();
            http.Timeout = TimeSpan.FromSeconds(15);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ZXDownloader/1.0");
            var json = await http.GetStringAsync("https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest");
            using var doc = JsonDocument.Parse(json);
            var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var local = await _engine.GetVersionAsync();

            if (tag is null || local is null)
            {
                ComponentMessage = Loc.Get("component_missing");
                return;
            }

            UpdateAvailable = IsNewer(tag, local);
            ComponentMessage = UpdateAvailable
                ? Loc.Get("component_update_available")
                : Loc.Get("component_up_to_date");
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("error_generic");
            AppServices.Current?.Logger.Error("Vérification des mises à jour échouée", ex);
        }
    }

    private static bool IsNewer(string remote, string local)
    {
        // yt-dlp utilise des versions datées (yyyy.mm.dd) : comparaison lexicographique valide.
        return string.Compare(remote.TrimStart('v'), local, StringComparison.OrdinalIgnoreCase) > 0;
    }

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        ErrorMessage = null;
        ComponentMessage = string.Empty;

        try
        {
            using var http = new HttpClient();
            http.Timeout = TimeSpan.FromMinutes(5);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ZXDownloader/1.0");
            var json = await http.GetStringAsync("https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest");
            using var doc = JsonDocument.Parse(json);

            string? assetUrl = null;
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                    // Le nom réel de l'asset GitHub est « yt-dlp.exe » (tiret) ;
                    // « yt_dlp.exe » (underscore) existe dans d'anciennes releases :
                    // on accepte les deux sinon la mise à jour échouait en silence.
                    if ((name == "yt-dlp.exe" || name == "yt_dlp.exe")
                        && asset.TryGetProperty("browser_download_url", out var u))
                        assetUrl = u.GetString();
                }
            }

            if (assetUrl is null)
            {
                ErrorMessage = Loc.Get("error_generic");
                // Journalisé maintenant : cette voie échouait en silence (aucune
                // trace dans les logs pour l'utilisateur ni pour le diagnostic).
                AppServices.Current?.Logger.Error(
                    "Mise à jour impossible : aucun asset « yt-dlp.exe » trouvé dans la dernière release GitHub.");
                return;
            }

            var services = AppServices.Current;
            var targetPath = Path.Combine(services!.ComponentsFolder, "yt-dlp.exe");

            // Téléchargement vers un fichier temporaire puis remplacement atomique :
            // une coupure pendant l'écriture ne doit pas laisser un binaire
            // corrompu sur le chemin final (qui sera exécuté au prochain téléchargement).
            var tempPath = targetPath + ".download";
            var bytes = await http.GetByteArrayAsync(assetUrl);

            // Garde anti-corruption/troncature : un binaire yt-dlp fait ~15-25 Mo ;
            // une réponse tronquée ou une page d'erreur du proxy est rejetée avant
            // d'écrire quoi que ce soit sur le binaire en place.
            if (bytes.Length < 1_000_000)
            {
                ErrorMessage = Loc.Get("error_generic");
                AppServices.Current?.Logger.Error(
                    $"Mise à jour annulée : asset téléchargé trop petit ({bytes.Length} octets) — binaire en place conservé.");
                return;
            }

            await File.WriteAllBytesAsync(tempPath, bytes);

            // Remplacement atomique : rename dans le même dossier (NTFS). L'ancien
            // binaire est remplacé en une seule opération, jamais à mi-chemin.
            if (File.Exists(targetPath))
                File.Replace(tempPath, targetPath, null);
            else
                File.Move(tempPath, targetPath);

            // Vérification réelle : le nouvel binaire en place doit s'exécuter et
            // rapporter une version (le composant est rechargé depuis le dossier).
            services.Locator.AddSearchFolder(services.ComponentsFolder);
            var version = await _engine.GetVersionAsync();
            ComponentMessage = version is null
                ? Loc.Get("component_missing")
                : $"{Loc.Get("component_version")} : {version}";
            UpdateAvailable = false;
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.Get("error_generic");
            AppServices.Current?.Logger.Error("Mise à jour de yt-dlp échouée", ex);
        }
    }

    private bool CanUpdate() => UpdateAvailable;

    partial void OnUpdateAvailableChanged(bool value) => UpdateCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void Diagnostics()
    {
        var services = AppServices.Current;
        if (services is not null)
            ShellOps.OpenFolder(services.LogFolder);
    }

}

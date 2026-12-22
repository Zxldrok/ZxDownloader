using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ZxDownloader.App.Localization;

namespace ZxDownloader.App;

/// <summary>État visuel d'une ligne d'étape de l'assistant d'installation :
/// en attente, en cours, terminée ou en échec. Posé par le coordinateur via
/// <see cref="InstallerWindow.UpdateStep"/> pour chaque étape (« ytdlp »,
/// « ffmpeg », « shortcut »).</summary>
public enum InstallerStepState
{
    /// <summary>Étape pas encore entamée : dot gris.</summary>
    Pending,
    /// <summary>Étape en cours : dot émeraude.</summary>
    Active,
    /// <summary>Étape terminée avec succès : dot vert.</summary>
    Done,
    /// <summary>Étape en échec : dot rouge.</summary>
    Failed,
}

/// <summary>
/// Fenêtre d'installation du premier lancement : suivi de l'installation des
/// composants externes (yt-dlp, FFmpeg) et de la création du raccourci Bureau,
/// puis accès à l'application via le bouton « Ouvrir ZX Downloader ». Thème
/// sombre identique à l'application (mêmes brushes du dictionnaire de thème,
/// même pattern de barre de titre que MainWindow). Les libellés sont résolus
/// via <see cref="Loc"/> à la construction ; les clés utilisées sont toutes
/// présentes dans Loc.cs (wizard_* et setup_*).
/// </summary>
public sealed partial class InstallerWindow : Window
{
    // Ligne pré-renderie par étape : dot de statut + ligne de détail optionnelle.
    // Le coordinateur ne manipule que ces deux éléments via UpdateStep.
    private sealed record StepRow(Ellipse Dot, TextBlock Detail);

    // Map id → ligne : les identifiants du coordinateur (« ytdlp », « ffmpeg »,
    // « shortcut ») sont résolus une fois ici.
    private readonly Dictionary<string, StepRow> _rows = new(StringComparer.OrdinalIgnoreCase);

    private readonly DispatcherQueue _queue;

    /// <summary>Émis quand l'utilisateur clique « Ouvrir ZX Downloader » après
    /// le succès de l'installation : l'orchestrateur ferme cette fenêtre et
    /// laisse place à l'application.</summary>
    public event EventHandler? StartRequested;

    /// <summary>Émis quand l'utilisateur clique « Réessayer » après un échec :
    /// l'orchestrateur relance l'installation des composants en échec.</summary>
    public event EventHandler? RetryRequested;

    public InstallerWindow()
    {
        InitializeComponent();
        _queue = DispatcherQueue;

        _rows["ytdlp"] = new(StepYtDlpDot, StepYtDlpDetail);
        _rows["ffmpeg"] = new(StepFfmpegDot, StepFfmpegDetail);
        _rows["shortcut"] = new(StepShortcutDot, StepShortcutDetail);

        ApplyLabels();

        // Chrome étendu : le logo émeraude de la barre de titre dessinée dans le
        // XAML prend la place du titre système ; les boutons de fenêtre restent
        // ceux du système, teintés noir pour se fondre dans le design sombre —
        // exactement le pattern de MainWindow.
        var titleBar = AppWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(255, 14, 15, 18);
        titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255, 35, 35, 38);
        titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(255, 45, 45, 48);
        titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 236, 236, 236);
        titleBar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(255, 14, 15, 18);
    }

    /// <summary>Pose les libellés localisés de l'assistant (titre, introduction,
    /// libellés des trois étapes et des trois panneaux). Les clés sont toutes
    /// présentes dans Loc.cs : wizard_title, wizard_intro, component_ytdlp,
    /// component_ffmpeg, wizard_shortcut_step, wizard_launch_button,
    /// setup_success_title, setup_success_body, setup_error_title,
    /// setup_retry_button, setup_close_button.</summary>
    private void ApplyLabels()
    {
        WizardTitleText.Text = Loc.Get("wizard_title");
        WizardIntroText.Text = Loc.Get("wizard_intro");

        // Libellés des composants : les clés existantes servent directement.
        StepYtDlpLabel.Text = Loc.Get("component_ytdlp");
        StepFfmpegLabel.Text = Loc.Get("component_ffmpeg");
        // Pas de clé dédiée pour le raccourci : la clé wizard_shortcut_step
        // est le libellé d'étape attendu (« Création du raccourci Bureau… »).
        StepShortcutLabel.Text = Loc.Get("wizard_shortcut_step");

        WizardLaunchButton.Content = Loc.Get("wizard_launch_button");
        SuccessTitleText.Text = Loc.Get("setup_success_title");
        SuccessBodyText.Text = Loc.Get("setup_success_body");
        ErrorTitleText.Text = Loc.Get("setup_error_title");
        WizardRetryButton.Content = Loc.Get("setup_retry_button");
        WizardCloseButton.Content = Loc.Get("setup_close_button");
    }

    /// <summary>Met à jour l'état visuel d'une étape : le dot prend la couleur
    /// de l'état (Pending gris, Active émeraude, Done vert, Failed rouge) et la
    /// ligne de détail s'affiche si un texte est fourni, se masque sinon.
    /// Appelable depuis n'importe quel fil : le transfert vers le fil UI est
    /// intégré. Les identifiants inconnus sont ignorés silencieusement.</summary>
    public void UpdateStep(string stepId, InstallerStepState state, string detail = "")
    {
        _queue.TryEnqueue(() =>
        {
            if (!_rows.TryGetValue(stepId, out var row)) return;

            row.Dot.Fill = state switch
            {
                InstallerStepState.Active => BrushFromResource("AccentBrush"),
                InstallerStepState.Done => BrushFromResource("SuccessBrush"),
                InstallerStepState.Failed => BrushFromResource("DangerBrush"),
                _ => BrushFromResource("TextSecondaryBrush"), // Pending : gris
            };

            row.Detail.Text = detail;
            row.Detail.Visibility = string.IsNullOrWhiteSpace(detail)
                ? Visibility.Collapsed
                : Visibility.Visible;
        });
    }

    /// <summary>Positionne la progression du téléchargement sur la barre de
    /// l'étape active : la barre passe en déterminée et le pourcentage (0-100,
    /// borné) est appliqué. Pendant les phases sans pourcentage (extraction,
    /// vérification), la barre reste indeterminée — le coordinateur n'a pas à
    /// la toucher. Appelable depuis n'importe quel fil.</summary>
    public void SetDownloadProgress(string stepId, double percent)
    {
        _queue.TryEnqueue(() =>
        {
            var clamped = Math.Clamp(percent, 0, 100);
            InstallProgressBar.IsIndeterminate = false;
            InstallProgressBar.Value = clamped;
        });
    }

    /// <summary>Bascule la fenêtre en état erreur : la barre de progression est
    /// masquée (un indicateur figé serait trompeur), le panneau erreur affiche
    /// le titre localisé et le message fourni (ou le message générique si le
    /// message est vide), avec les boutons « Réessayer » et « Fermer ». Le
    /// panneau succès est masqué. Appelable depuis n'importe quel fil.</summary>
    public void ShowError(string message)
    {
        _queue.TryEnqueue(() =>
        {
            InstallProgressBar.Visibility = Visibility.Collapsed;
            SuccessCard.Visibility = Visibility.Collapsed;

            ErrorBodyText.Text = string.IsNullOrWhiteSpace(message)
                ? Loc.Get("error_generic")
                : message;
            ErrorCard.Visibility = Visibility.Visible;
        });
    }

    /// <summary>Bascule la fenêtre en état succès : la barre de progression est
    /// masquée, le panneau succès affiche le titre et le corps localisés, et le
    /// bouton « Ouvrir ZX Downloader » devient l'action possible. Le panneau
    /// erreur est masqué. Appelable depuis n'importe quel fil.</summary>
    public void ShowSuccess()
    {
        _queue.TryEnqueue(() =>
        {
            InstallProgressBar.Visibility = Visibility.Collapsed;
            ErrorCard.Visibility = Visibility.Collapsed;
            SuccessCard.Visibility = Visibility.Visible;
        });
    }

    /// <summary>Clic sur « Ouvrir ZX Downloader » : l'événement StartRequested
    /// est émis pour que l'orchestrateur ferme la fenêtre et ouvre
    /// l'application. La fenêtre ne se ferme pas ici — la décision de cycle de
    /// vie appartient à l'orchestrateur.</summary>
    private void OnLaunchClicked(object sender, RoutedEventArgs e)
    {
        StartRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clic sur « Réessayer » : le panneau erreur est replié et la
    /// barre de progression ré-affichée en indeterminée pour le parcours de
    /// reprise, puis l'événement RetryRequested est émis pour que
    /// l'orchestrateur relance l'installation.</summary>
    private void OnRetryClicked(object sender, RoutedEventArgs e)
    {
        ErrorCard.Visibility = Visibility.Collapsed;
        InstallProgressBar.IsIndeterminate = true;
        InstallProgressBar.Value = 0;
        InstallProgressBar.Visibility = Visibility.Visible;
        RetryRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clic sur « Fermer » dans le panneau erreur : l'utilisateur
    /// choisit de quitter l'assistant sans repasser par l'application ; la
    /// fenêtre se ferme elle-même (aucun événement du contrat à émettre).</summary>
    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        Close();
    }

    /// <summary>Récupère un brush du dictionnaire de thème sombre fusionné dans
    /// les ressources de l'application (même mécanisme que MainWindow pour les
    /// dots de statut).</summary>
    private static Brush BrushFromResource(string key) =>
        (Brush)Application.Current!.Resources[key];
}

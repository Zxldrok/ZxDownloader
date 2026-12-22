using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using ZxDownloader.App.Services;
using ZxDownloader.App.ViewModels;

namespace ZxDownloader.App.Pages;

public sealed partial class DownloadPage : Page
{
    public DownloadViewModel ViewModel { get; }

    public DownloadPage()
    {
        // Le ViewModel doit être assigné AVANT InitializeComponent() : les
        // liaisons x:Bind ViewModel.* sont établies à ce moment-là ; avec une
        // propriété encore null, elles ne s'abonnent jamais aux changements
        // (bouton Analyser jamais réactivé tant que la page n'est pas recréée).
        var services = AppServices.Current!;
        ViewModel = services.DownloadVm;
        DataContext = ViewModel;
        InitializeComponent();

        // Avec x:Bind TwoWay, un TextBox ne pousse son texte vers le ViewModel
        // que sur LostFocus : tant que le focus reste dans le champ, UrlInput
        // ne change pas et le bouton Analyser ne s'active jamais. On sincronise
        // à chaque frappe/collage (le setter ignore les valeurs identiques,
        // donc pas de boucle).
        UrlBox.TextChanged += (_, _) => ViewModel.UrlInput = UrlBox.Text;
        DestinationBox.TextChanged += (_, _) => ViewModel.DestinationFolder = DestinationBox.Text;

        // La plateforme peut donner le focus initial au champ URL au démarrage :
        // pour garder l'état statique propre (aucun rectangle ni caret autour
        // du champ), le focus est détaché pendant quelques instants après le
        // chargement. Le caret réapparaît naturellement dès que l'utilisateur
        // clique le champ ; la boucle s'arrête aussitôt s'il commence à saisir.
        // Garde : la page est pré-créée puis basculée par visibilité — Loaded
        // peut se repayer à chaque affichage ; sans garde, les gestionnaires
        // de focus s'accumuleraient et des boucles se chevaucheraient.
        bool focusDetourStarted = false;
        this.Loaded += async (_, _) =>
        {
            if (focusDetourStarted) return;
            focusDetourStarted = true;
            var stop = false;
            var urlFocused = true;
            UrlBox.GotFocus += (_, _) => urlFocused = true;
            UrlBox.LostFocus += (_, _) => urlFocused = false;
            // Le clic utilisateur relance le focus normalement et coupe la boucle.
            UrlBox.PointerPressed += (_, _) => stop = true;
            // Toute touche clavier (Tab, flèches, saisie) trahit une intention
            // utilisateur : la boucle s'arrête aussi, au lieu de repyer le focus
            // et de coincer la navigation clavier pendant quelques secondes.
            this.PreviewKeyDown += (_, _) => stop = true;
            for (var i = 0; i < 80 && !stop; i++)
            {
                await Task.Delay(100);
                try
                {
                    // Détacher le focus du champ URL vers le sink invisible :
                    // le champ garde sa couleur statique #16171B au démarrage,
                    // sans caret ni rectangle. Le clic utilisateur, lui, met le
                    // champ à focus normalement.
                    if (urlFocused) FocusSink.Focus(FocusState.Programmatic);
                }
                catch
                {
                    break;
                }
            }
        };
    }

    private async void OnPasteClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var view = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (view.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                // GetResults() échoue ("méthode appelée à un moment inattendu")
                // quand l'opération n'est pas terminée : il faut la attendre.
                var text = await view.GetTextAsync();
                if (!string.IsNullOrWhiteSpace(text))
                    ViewModel.UrlInput = text;
            }
        }
        catch (Exception ex)
        {
            // Le presse-papiers peut être verrouillé par un autre processus.
            AppServices.Current?.Logger.Error("Coller : lecture du presse-papiers impossible", ex);
        }
    }

    private async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        var app = (App?)Application.Current;
        if (app?.MainWindow is null) return;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(app.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.SuggestedStartLocation = PickerLocationId.Desktop;
        picker.FileTypeFilter.Add("*");

        var file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            var folder = Path.GetDirectoryName(file.Path);
            if (folder is not null)
                ViewModel.OnFolderChosen(folder);
        }
    }
}

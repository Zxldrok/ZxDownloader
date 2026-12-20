using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ZxDownloader.App.Localization;

namespace ZxDownloader.App.Services;

/// <summary>
/// Dialogue de confirmation générique pour les actions destructives
/// (retrait d'une tâche, annulation d'un téléchargement en cours).
/// Retourne vrai seulement si l'utilisateur valide par le bouton primaire ;
/// en cas d'absence de fenêtre, l'action est refusée plutôt que lancée
/// à l'aveugle.
/// </summary>
public static class ConfirmationDialog
{
    public static async Task<bool> ShowAsync(string title, string message)
    {
        var app = Application.Current as ZxDownloader.App.App;
        if (app?.MainWindow is null) return false;

        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = Loc.Get("confirm_button"),
            CloseButtonText = Loc.Get("dialog_close"),
            // Même résolution du XamlRoot que ConversionDialog : hors code-behind
            // de page, la fenêtre principale est le référent en WinUI 3.
            XamlRoot = app.MainWindow.Content.XamlRoot,
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}

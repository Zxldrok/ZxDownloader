using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ZxDownloader.App.Localization;
using ZxDownloader.App.Services;
using ZxDownloader.Core.Models;

namespace ZxDownloader.App.Services;

/// <summary>
/// Dialogue de conversion : choix du format cible et du débit audio.
/// La conversion est lancée comme une tâche distincte, avec sa propre
/// progression ; la qualité du source n'est pas « améliorée » (le texte
/// l'indique explicitement).
/// </summary>
public static class ConversionDialog
{
    private static readonly string[] VideoTargets = ["mp4", "mkv", "webm", "mov"];
    private static readonly string[] AudioTargets = ["mp3", "m4a", "flac", "wav", "opus"];
    private static readonly int[] Bitrates = [128, 192, 256, 320];

    public static async Task ShowAsync(ConversionService conversions, DownloadTask task)
    {
        var app = Application.Current as ZxDownloader.App.App;
        if (app?.MainWindow is null) return;

        var targetBox = new ComboBox();
        foreach (var ext in VideoTargets.Concat(AudioTargets))
            targetBox.Items.Add(ext);
        targetBox.SelectedItem = VideoTargets[0];

        var bitrateBox = new ComboBox();
        bitrateBox.Items.Add("—");
        foreach (var bitrate in Bitrates)
            bitrateBox.Items.Add($"{bitrate} kb/s");
        bitrateBox.SelectedItem = "—";

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = Loc.Get("conversion_target"),
            Style = (Style)Application.Current.Resources["FieldLabelStyle"],
        });
        panel.Children.Add(targetBox);
        panel.Children.Add(new TextBlock
        {
            Text = Loc.Get("conversion_audio_bitrate"),
            Style = (Style)Application.Current.Resources["FieldLabelStyle"],
            Margin = new Thickness(0, 10, 0, 6),
        });
        panel.Children.Add(bitrateBox);
        panel.Children.Add(new TextBlock
        {
            Text = Loc.Get("conversion_note"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        var dialog = new ContentDialog
        {
            Title = Loc.Get("conversion_section"),
            Content = panel,
            PrimaryButtonText = Loc.Get("conversion_button"),
            CloseButtonText = Loc.Get("dialog_close"),
            XamlRoot = app.MainWindow.Content.XamlRoot,
        };

        var result = dialog.ShowAsync(); // noqa : affichage asynchrone du dialogue
        var decision = await result;
        if (decision != ContentDialogResult.Primary)
            return;

        var target = targetBox.SelectedItem as string ?? VideoTargets[0];
        int? kbps = null;
        var bitrateText = bitrateBox.SelectedItem as string;
        if (bitrateText is not null && bitrateText != "—"
            && int.TryParse(bitrateText.Split(' ')[0], out var parsed))
            kbps = parsed;

        await conversions.CreateAsync(task, target, kbps);
    }
}

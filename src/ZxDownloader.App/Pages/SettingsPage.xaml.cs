using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using ZxDownloader.App.Services;
using ZxDownloader.App.ViewModels;

namespace ZxDownloader.App.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    public SettingsPage()
    {
        // ViewModel assigné avant InitializeComponent() pour que les liaisons
        // x:Bind ViewModel.* se connectent correctement (voir DownloadPage).
        var services = AppServices.Current!;
        ViewModel = services.SettingsVm;
        DataContext = ViewModel;
        InitializeComponent();

        // x:Bind TwoWay ne sync le TextBox que sur LostFocus : on sincronise
        // à chaque frappe pour que la sauvegarde prenne en compte la saisie.
        DestinationBox.TextChanged += (_, _) => ViewModel.DestinationFolder = DestinationBox.Text;
        SpeedLimitBox.TextChanged += (_, _) => ViewModel.SpeedLimit = SpeedLimitBox.Text;
    }

    private async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        var app = (App?)Microsoft.UI.Xaml.Application.Current;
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

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ZxDownloader.App.Services;
using ZxDownloader.App.ViewModels;

namespace ZxDownloader.App.Pages;

public sealed partial class QueuePage : Page
{
    public QueueViewModel ViewModel { get; }

    public QueuePage()
    {
        // ViewModel assigné avant InitializeComponent() pour que les liaisons
        // x:Bind ViewModel.* se connectent correctement (voir DownloadPage).
        var services = AppServices.Current!;
        ViewModel = services.QueueVm;
        DataContext = ViewModel;
        InitializeComponent();
    }
}

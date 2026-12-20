using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ZxDownloader.App.Services;
using ZxDownloader.App.ViewModels;

namespace ZxDownloader.App.Pages;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; }

    public HistoryPage()
    {
        // ViewModel assigné avant InitializeComponent() pour que les liaisons
        // x:Bind ViewModel.* se connectent correctement (voir DownloadPage).
        var services = AppServices.Current!;
        ViewModel = services.HistoryVm;
        DataContext = ViewModel;
        InitializeComponent();

        // x:Bind TwoWay ne sync le TextBox que sur LostFocus : on sincronise
        // à chaque frappe pour que la recherche réagisse immédiatement.
        SearchBox.TextChanged += (_, _) => ViewModel.SearchQuery = SearchBox.Text;
    }
}

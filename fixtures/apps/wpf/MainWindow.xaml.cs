using System.Windows;

namespace PantomimaWpfTestApp;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        Loaded += async (_, _) => await _vm.StartAsync();
    }

    // Opening a window is the view's job, so this one lives in code-behind.
    private void OnDeleteOrder(object sender, RoutedEventArgs e)
    {
        var dialog = new ConfirmWindow("Delete order 1?") { Owner = this };
        _vm.Status = dialog.ShowDialog() == true ? "Deleted order 1" : "Kept order 1";
    }
}

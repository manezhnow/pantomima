using System.Windows;
using System.Windows.Threading;

namespace PantomimaWpfTestApp;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Publish turns on a moment after launch, to test auto-waiting.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        timer.Tick += (_, _) =>
        {
            publish.IsEnabled = true;
            timer.Stop();
        };
        timer.Start();
    }

    private void OnSave(object sender, RoutedEventArgs e) => status.Text = "Saved: " + editor.Text;
}

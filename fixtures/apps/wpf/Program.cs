using System.Windows;

namespace PantomimaWpfTestApp;

public static class Program
{
    [STAThread]
    public static void Main() => new Application().Run(new MainWindow());
}

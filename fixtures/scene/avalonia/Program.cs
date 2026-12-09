using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace PantomimaSceneAvalonia;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The same command line as the other implementations; this one has only the form screen.
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--screen" && i + 1 < args.Length && args[i + 1] != "form")
            {
                Console.Error.WriteLine($"unknown screen {args[i + 1]}; this implementation has form");
                return 2;
            }
        }
        return AppBuilder.Configure<SceneApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

public sealed class SceneApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = new FormWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

/// Screen "form" of scene.json.
public sealed class FormWindow : Window
{
    public FormWindow()
    {
        var status = Id(new TextBlock { Text = "Ready", Margin = new Thickness(0, 12, 0, 0) }, "status");
        var editor = Id(new TextBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left }, "editor", "Text editor");

        var save = Button("save", "Save");
        save.Click += (_, _) => status.Text = "Saved: " + editor.Text;

        var cancel = Button("cancel", "Cancel");
        cancel.IsEnabled = false;

        // Turns on a moment after launch, to test auto-waiting.
        var publish = Button("publish", "Publish");
        publish.IsEnabled = false;
        publish.Click += (_, _) => status.Text = "Published";
        DispatcherTimer.RunOnce(() => publish.IsEnabled = true, TimeSpan.FromMilliseconds(800));

        var wrap = Id(new CheckBox { Content = "Word wrap", Margin = new Thickness(0, 8, 0, 0) }, "wrap");
        wrap.IsCheckedChanged += (_, _) => status.Text = wrap.IsChecked == true ? "Word wrap: on" : "Word wrap: off";

        var size = Id(new ComboBox { Width = 200, Margin = new Thickness(0, 8, 0, 0), ItemsSource = new[] { "Small", "Medium", "Large" }, SelectedIndex = 0 }, "size", "Size");
        size.SelectionChanged += (_, _) => status.Text = "Size: " + size.SelectedItem;

        var volume = Id(new Slider { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Minimum = 0, Maximum = 100, Value = 20 }, "volume", "Volume");
        volume.ValueChanged += (_, e) => status.Text = $"Volume: {e.NewValue:0}";

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.AddRange([editor, save, cancel, publish, wrap, size, volume, status]);

        Title = "Pantomima Scene: form";
        Width = 420;
        Height = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = panel;
    }

    private static T Id<T>(T control, string testId, string? name = null) where T : Control
    {
        AutomationProperties.SetAutomationId(control, testId);
        if (name is not null) AutomationProperties.SetName(control, name);
        return control;
    }

    private static Button Button(string testId, string text) =>
        Id(new Button { Content = text, Margin = new Thickness(0, 4, 0, 0) }, testId);
}

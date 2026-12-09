using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PantomimaSceneWpf;

/// Screen "form" of scene.json.
public sealed class FormWindow : Window
{
    public FormWindow()
    {
        var status = Ui.Status();
        var editor = new TextBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left }.Id("editor", "Text editor");

        var save = Ui.Button("save", "Save");
        save.Click += (_, _) => status.Text = "Saved: " + editor.Text;

        var cancel = Ui.Button("cancel", "Cancel");
        cancel.IsEnabled = false;

        // Turns on a moment after launch, to test auto-waiting.
        var publish = Ui.Button("publish", "Publish");
        publish.IsEnabled = false;
        publish.Click += (_, _) => status.Text = "Published";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        timer.Tick += (_, _) => { timer.Stop(); publish.IsEnabled = true; };
        timer.Start();

        var wrap = new CheckBox { Content = "Word wrap", Margin = new Thickness(0, 8, 0, 0) }.Id("wrap");
        wrap.Checked += (_, _) => status.Text = "Word wrap: on";
        wrap.Unchecked += (_, _) => status.Text = "Word wrap: off";

        var size = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), ItemsSource = new[] { "Small", "Medium", "Large" }, SelectedIndex = 0 }.Id("size", "Size");
        size.SelectionChanged += (_, _) => status.Text = "Size: " + size.SelectedItem;

        var volume = new Slider { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Minimum = 0, Maximum = 100, Value = 20, TickFrequency = 10 }.Id("volume", "Volume");
        volume.ValueChanged += (_, e) => status.Text = $"Volume: {e.NewValue:0}";

        var panel = new StackPanel { Margin = new Thickness(16) };
        foreach (UIElement e in new UIElement[] { editor, save, cancel, publish, wrap, size, volume, status }) panel.Children.Add(e);

        Title = "Pantomima Scene: form";
        Width = 420;
        Height = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = panel;
    }
}

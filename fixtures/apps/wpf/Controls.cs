using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PantomimaWpfTestApp;

/// A custom control that draws itself and handles mouse clicks, like many in real apps. Its automation
/// peer gives it a name and bounds but no Invoke pattern, so only pointer input can click it.
public sealed class ColorTile : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(ColorTile),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(ColorTile));

    public static readonly DependencyProperty CommandParameterProperty =
        DependencyProperty.Register(nameof(CommandParameter), typeof(object), typeof(ColorTile));

    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    public object? CommandParameter { get => GetValue(CommandParameterProperty); set => SetValue(CommandParameterProperty, value); }

    protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Fill, null, new Rect(RenderSize));

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Command?.Execute(CommandParameter);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ColorTilePeer(this);

    private sealed class ColorTilePeer(ColorTile owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override string GetClassNameCore() => nameof(ColorTile);
    }
}

/// A modal confirmation dialog, opened with ShowDialog.
public sealed class ConfirmWindow : Window
{
    public ConfirmWindow(string question)
    {
        Title = "Confirm delete";
        Width = 300;
        Height = 140;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        var yes = new Button { Name = "confirmDelete", Content = "Delete", IsDefault = true, Width = 80, Margin = new Thickness(4) };
        yes.Click += (_, _) => DialogResult = true;
        var no = new Button { Name = "keep", Content = "Keep", IsCancel = true, Width = 80, Margin = new Thickness(4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(yes);
        buttons.Children.Add(no);
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(new TextBlock { Text = question });
        Content = root;
    }
}

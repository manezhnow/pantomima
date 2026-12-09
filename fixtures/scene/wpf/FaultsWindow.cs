using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PantomimaSceneWpf;

/// Screen "faults" of scene.json: a hung UI thread, slow accessibility, a window over the target,
/// a keyboard layout switch and a log of the input the window received.
public sealed partial class FaultsWindow : Window
{
    private const int MaxLogLines = 500;
    private readonly SceneOptions _options;
    private readonly TextBlock _status = Ui.Status();
    private readonly TextBox _log;
    private readonly List<string> _lines = [];
    private Window? _overlay;

    public FaultsWindow(SceneOptions options)
    {
        _options = options;

        var hang = Ui.Button("hang", "Hang");
        hang.Click += (_, _) =>
        {
            Thread.Sleep(_options.HangMs);
            _status.Text = $"Hung for {_options.HangMs} ms";
        };

        var slow = new SlowButton(options.SlowMs) { Content = "Slow", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(8, 2, 8, 2) }.Id("slow");
        slow.Click += (_, _) => _status.Text = "Slow pressed";

        var target = Ui.Button("overlay-target", "Overlay target");
        target.Click += (_, _) => _status.Text = "Target pressed";

        var showOverlay = Ui.Button("show-overlay", "Show overlay");
        showOverlay.Click += (_, _) =>
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_options.OverlayDelayMs) };
            timer.Tick += (_, _) => { timer.Stop(); ShowOverlay(target); };
            timer.Start();
        };

        var switchLayout = Ui.Button("switch-layout", "Switch layout");
        switchLayout.Click += (_, _) => _status.Text = SwitchLayout(_options.Layout);

        var input = new TextBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) }.Id("input-target", "Input target");

        _log = new TextBox
        {
            IsReadOnly = true,
            Height = 140,
            Margin = new Thickness(0, 8, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"),
        }.Id("input-log", "Input log");

        var clear = Ui.Button("clear-log", "Clear log");
        clear.Click += (_, _) => { _lines.Clear(); _log.Text = ""; };

        var panel = new StackPanel { Margin = new Thickness(16) };
        foreach (UIElement e in new UIElement[] { hang, slow, target, showOverlay, switchLayout, input, _log, clear, _status }) panel.Children.Add(e);

        // Every input event the window receives, handled or not, before any control sees it.
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler((_, e) =>
        {
            Log($"key-down vk:0x{Vk(e):X2}{Mods()}");
            if (_options.KeyDelayMs > 0) Thread.Sleep(_options.KeyDelayMs); // a busy UI thread: GC, JIT, a slow handler
        }), true);
        AddHandler(PreviewKeyUpEvent, new KeyEventHandler((_, e) => Log($"key-up vk:0x{Vk(e):X2}{Mods()}")), true);
        AddHandler(PreviewTextInputEvent, new TextCompositionEventHandler((_, e) => Log("text " + Escape(e.Text))), true);
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) => Log($"mouse-down {Button(e.ChangedButton)} {Point(e)}")), true);
        AddHandler(PreviewMouseUpEvent, new MouseButtonEventHandler((_, e) => Log($"mouse-up {Button(e.ChangedButton)} {Point(e)}")), true);
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler((_, e) => Log($"wheel 0,{e.Delta}")), true);

        Title = "Pantomima Scene: faults";
        Width = 440;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = panel;
        Closed += (_, _) => _overlay?.Close();
    }

    private static int Vk(KeyEventArgs e) => KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);

    private static string Mods()
    {
        var m = Keyboard.Modifiers;
        var parts = new List<string>();
        if (m.HasFlag(ModifierKeys.Control)) parts.Add("ctrl");
        if (m.HasFlag(ModifierKeys.Shift)) parts.Add("shift");
        if (m.HasFlag(ModifierKeys.Alt)) parts.Add("alt");
        if (m.HasFlag(ModifierKeys.Windows)) parts.Add("meta");
        return parts.Count == 0 ? "" : " mods:" + string.Join("+", parts);
    }

    private static string Button(MouseButton b) => b switch
    {
        MouseButton.Left => "left",
        MouseButton.Right => "right",
        MouseButton.Middle => "middle",
        _ => b.ToString().ToLowerInvariant(),
    };

    private string Point(MouseEventArgs e)
    {
        var p = e.GetPosition((IInputElement)Content);
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(p.X)},{Math.Round(p.Y)}");
    }

    /// Control characters become \n, \t, \u0008 and so on, so that one event stays one line.
    public static string Escape(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            sb.Append(c switch
            {
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\\' => "\\\\",
                _ when char.IsControl(c) => $"\\u{(int)c:x4}",
                _ => c.ToString(),
            });
        }
        return sb.ToString();
    }

    private void Log(string line)
    {
        _lines.Add(line);
        if (_lines.Count > MaxLogLines) _lines.RemoveAt(0);
        _log.Text = string.Join("\n", _lines);
        _log.ScrollToEnd();
    }

    /// A topmost, borderless, non-activating window exactly over the target.
    private void ShowOverlay(FrameworkElement target)
    {
        _overlay?.Close();
        var source = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("target is not shown");
        var fromDevice = source.CompositionTarget!.TransformFromDevice;
        var topLeft = fromDevice.Transform(target.PointToScreen(new Point(0, 0)));
        var bottomRight = fromDevice.Transform(target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight)));
        var close = new Button { Content = "Close overlay" }.Id("overlay-close");
        _overlay = new Window
        {
            Title = "Pantomima Scene: overlay",
            Owner = this,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = topLeft.X,
            Top = topLeft.Y,
            Width = bottomRight.X - topLeft.X,
            Height = bottomRight.Y - topLeft.Y,
            Content = close,
        };
        // A borderless WPF window has no title bar, and UIA names it after its content ('Close overlay'),
        // so the title is set as the accessible name too.
        System.Windows.Automation.AutomationProperties.SetName(_overlay, _overlay.Title);
        close.Click += (_, _) => _overlay?.Close();
        _overlay.Closed += (_, _) => _overlay = null;
        _overlay.Show();
        _status.Text = "Overlay shown";
    }

    private static readonly Dictionary<string, string> Layouts = new()
    {
        ["ru"] = "00000419",
        ["us"] = "00000409",
        ["fr"] = "0000040C",
        ["de"] = "00000407",
    };

    /// Activates a keyboard layout for this UI thread, as a user switching layouts would.
    private static string SwitchLayout(string layout)
    {
        var klid = Layouts.GetValueOrDefault(layout, layout);
        var hkl = LoadKeyboardLayout(klid, KlfActivate | KlfSetForProcess);
        if (hkl == 0) return $"Layout failed: LoadKeyboardLayout({klid}) error {Marshal.GetLastPInvokeError()}";
        var active = GetKeyboardLayout(0);
        var lang = (int)(active & 0xFFFF);
        var wanted = Convert.ToInt32(klid, 16) & 0xFFFF;
        return lang == wanted ? $"Layout: {klid}" : $"Layout failed: active language is 0x{lang:X4}, not 0x{wanted:X4}";
    }

    private const uint KlfActivate = 0x00000001;
    private const uint KlfSetForProcess = 0x00000100;

    [LibraryImport("user32.dll", EntryPoint = "LoadKeyboardLayoutW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint LoadKeyboardLayout(string klid, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetKeyboardLayout(uint threadId);
}

/// A button whose every accessibility read (name, bounds, enabled, focus) takes the given time,
/// like a provider in a busy or badly written app. The delay runs on the UI thread, as it would there.
public sealed class SlowButton(int delayMs) : Button
{
    protected override AutomationPeer OnCreateAutomationPeer() => new SlowPeer(this, delayMs);

    private sealed class SlowPeer(SlowButton owner, int delayMs) : ButtonAutomationPeer(owner)
    {
        private T Slow<T>(Func<T> read)
        {
            Thread.Sleep(delayMs);
            return read();
        }

        protected override string GetNameCore() => Slow(base.GetNameCore);
        protected override Rect GetBoundingRectangleCore() => Slow(base.GetBoundingRectangleCore);
        protected override bool IsEnabledCore() => Slow(base.IsEnabledCore);
        protected override bool IsKeyboardFocusableCore() => Slow(base.IsKeyboardFocusableCore);
    }
}

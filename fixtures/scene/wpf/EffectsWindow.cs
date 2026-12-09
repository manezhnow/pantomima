using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PantomimaSceneWpf;

/// Screen "effects" of scene.json: list items whose UIA Select answers success and selects nothing,
/// as the instance rows of cTrader do (fact win.uia.invoke-silent-noop). A left click selects.
public sealed class EffectsWindow : Window
{
    public EffectsWindow()
    {
        var status = Ui.Status();
        var picker = new PickList { Margin = new Thickness(0, 0, 0, 8) }.Id("picker", "Picker");
        foreach (var name in new[] { "Alpha", "Beta" })
        {
            var item = new Pick(name).Id("pick-" + name.ToLowerInvariant(), name);
            item.MouseLeftButtonUp += (_, _) =>
            {
                foreach (Pick p in picker.Children) p.IsSelected = p == item;
                status.Text = "Picked: " + name;
            };
            picker.Children.Add(item);
        }

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(picker);
        panel.Children.Add(status);

        Title = "Pantomima Scene: effects";
        Width = 320;
        Height = 240;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = panel;
    }
}

/// A list: its items are its children in UIA.
public sealed class PickList : StackPanel
{
    protected override AutomationPeer OnCreateAutomationPeer() => new PickListPeer(this);

    private sealed class PickListPeer(PickList owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
        protected override string GetClassNameCore() => nameof(PickList);
    }
}

/// A list item that a click selects; its SelectionItem pattern answers Select with success and
/// does nothing.
public sealed class Pick : Border
{
    private bool _selected;

    public Pick(string text)
    {
        Width = 200;
        Padding = new Thickness(8, 4, 8, 4);
        Margin = new Thickness(0, 2, 0, 2);
        Background = Brushes.WhiteSmoke;
        HorizontalAlignment = HorizontalAlignment.Left;
        Child = new TextBlock { Text = text };
    }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            _selected = value;
            Background = value ? Brushes.LightSteelBlue : Brushes.WhiteSmoke;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new PickPeer(this);

    private sealed class PickPeer(Pick owner) : FrameworkElementAutomationPeer(owner), ISelectionItemProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
        protected override string GetClassNameCore() => nameof(Pick);

        // The text inside is the item's name, not an element of its own.
        protected override List<AutomationPeer>? GetChildrenCore() => null;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.SelectionItem ? this : base.GetPattern(patternInterface);

        public bool IsSelected => ((Pick)Owner).IsSelected;

        public IRawElementProviderSimple? SelectionContainer => null;

        /// Success without effect: the fault this screen injects.
        public void Select()
        {
        }

        public void AddToSelection()
        {
        }

        public void RemoveFromSelection()
        {
        }
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PantomimaSceneWpf;

/// Small helpers so each screen reads like scene.json: a test id (UIA AutomationId) and an accessible name.
public static class Ui
{
    public static T Id<T>(this T element, string testId, string? name = null) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(element, testId);
        if (name is not null) AutomationProperties.SetName(element, name);
        return element;
    }

    public static Button Button(string testId, string text) =>
        new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(8, 2, 8, 2) }.Id(testId);

    public static TextBlock Status() => new TextBlock { Text = "Ready", Margin = new Thickness(0, 12, 0, 0) }.Id("status");
}

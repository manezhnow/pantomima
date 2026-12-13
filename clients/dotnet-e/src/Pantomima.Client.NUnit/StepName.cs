using System.Globalization;
using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client.NUnit;

/// The title of a client call in a report: what a person would say they did, with the selector in the
/// corpus syntax (`click {testId="save"}`, `fill {testId="editor"} with "hello"`).
public static class StepName
{
    public static string Of(MethodSpec method, object @params, Selector? target)
    {
        ArgumentNullException.ThrowIfNull(method);
        var t = target?.ToString();
        return @params switch
        {
            ClickParams p when method.Name == "locator.focus" => $"focus {t}",
            ClickParams p => p.Via is { } via ? $"click {t} via {via}" : $"click {t}",
            FillParams p => $"fill {t} with {Quote(p.Value)}",
            ExpectParams p => p.Expected is { } e ? $"expect {t} {p.Condition} {Quote(e)}" : $"expect {t} {p.Condition}",
            PressParams p => $"press {p.Key} on {t}",
            TypeParams p => $"type {Quote(p.Text)} into {t}",
            CountParams => $"count {t}",
            KeyboardPressParams p => $"press {p.Key}",
            KeyboardTypeParams p => $"type {Quote(p.Text)}",
            LaunchParams p => $"launch {p.Path}",
            ActivateParams p => $"activate {p.Aumid}",
            AttachParams p => $"attach pid {p.Pid.ToString(CultureInfo.InvariantCulture)}",
            _ => method.Name,
        };
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

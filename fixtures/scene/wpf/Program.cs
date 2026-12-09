using System.Windows;

namespace PantomimaSceneWpf;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        SceneOptions options;
        try
        {
            options = SceneOptions.Parse(args);
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        Window window = options.Screen switch
        {
            "form" => new FormWindow(),
            "rows" => new RowsWindow(),
            "faults" => new FaultsWindow(options),
            "effects" => new EffectsWindow(),
            _ => throw new InvalidOperationException("unreachable"),
        };
        return new Application().Run(window);
    }
}

/// Command line of every scene implementation; scene.json documents it under app.launch.
public sealed record SceneOptions(string Screen, int HangMs, int SlowMs, int OverlayDelayMs, string Layout, int KeyDelayMs = 0)
{
    public static readonly string[] Screens = ["form", "rows", "faults", "effects"];

    public static SceneOptions Parse(string[] args)
    {
        var o = new SceneOptions("form", 5000, 1000, 500, "ru");
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
            int Ms() => int.TryParse(Next(), out var n) && n >= 0 ? n : throw new ArgumentException($"{args[i - 1]} needs a number of milliseconds");
            o = args[i] switch
            {
                "--screen" => o with { Screen = Next() },
                "--hang-ms" => o with { HangMs = Ms() },
                "--slow-ms" => o with { SlowMs = Ms() },
                "--overlay-delay-ms" => o with { OverlayDelayMs = Ms() },
                "--layout" => o with { Layout = Next() },
                "--key-delay-ms" => o with { KeyDelayMs = Ms() },
                _ => throw new ArgumentException($"unknown argument {args[i]}"),
            };
        }
        if (!Screens.Contains(o.Screen)) throw new ArgumentException($"unknown screen {o.Screen}; this implementation has {string.Join(", ", Screens)}");
        return o;
    }
}

using System.Collections.Generic;
using System.Globalization;
using Adk360.Controls;
using Adk360.Platform;
using Avalonia;

namespace X360Gram;

public class App : Application
{
    public override void Initialize() => Styles.Add(new XboxTheme());
}

public static class Program
{
    public static int Main(string[] args)
    {
        UpdateChecker.CleanupOldUpdateFiles();
        double seconds = args.Length > 0 ? double.Parse(args[0], CultureInfo.InvariantCulture) : 0;
        SplashScreen.Hold(maxSeconds: 60);
        return XboxApp.Run<App>(
            () => new MainView(seconds),
            builder =>
            {
                AppFonts.AddFallbacks(
                    builder,
                    "X360Gram",
                    "Fonts",
                    new[] { "Twemoji Mozilla" },
                    new Dictionary<string, string> { ["Twemoji Mozilla"] = "Twemoji.Mozilla.ttf" });
                AppFonts.Preload("Twemoji Mozilla");
            });
    }
}

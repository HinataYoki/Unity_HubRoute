using Avalonia;
using System;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.Fonts;

namespace HubRoute;

class Program
{
    private static readonly Color s_accent = Color.Parse("#226F5C");

    /// <summary>Starts the classic desktop application lifetime.</summary>
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    /// <summary>Builds the platform-detected Avalonia application used by runtime and tests.</summary>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .WithArcFonts()
            .UseArc(arc => arc
                .UseArcControls()
                .WithTheme(theme => theme
                    .Appearance(ArcAppearance.System)
                    .Accent(s_accent)))
            .LogToTrace();
}

using Avalonia;
using System;
using System.IO;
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
    {
        var builder = AppBuilder.Configure<App>();
        if (OperatingSystem.IsMacOS())
        {
            var nativeLibraryPath = Path.Combine(AppContext.BaseDirectory, "libAvaloniaNative.dylib");
            if (!File.Exists(nativeLibraryPath))
            {
                throw new FileNotFoundException(
                    "The Avalonia macOS native library is missing from the application bundle.",
                    nativeLibraryPath);
            }

            builder = builder.With(new AvaloniaNativePlatformOptions
            {
                AvaloniaNativeLibraryPath = nativeLibraryPath
            });
        }

        return builder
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
}

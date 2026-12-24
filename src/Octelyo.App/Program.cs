using Avalonia;
using Avalonia.Logging;

namespace Octelyo.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var widgetOnly = args.Any(a => string.Equals(a, "--widget", StringComparison.OrdinalIgnoreCase));
        BuildAvaloniaApp(widgetOnly).StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(widgetOnly: false);

    public static AppBuilder BuildAvaloniaApp(bool widgetOnly)
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace(LogEventLevel.Warning);

        if (widgetOnly && OperatingSystem.IsWindows())
        {
            // Avoid initializing a full GPU/D3D11/ANGLE driver context and bundled Inter fonts
            // for a tiny 256x74 floating widget on Windows (native Segoe UI is always available).
            builder = builder.With(new Win32PlatformOptions
            {
                RenderingMode = [Win32RenderingMode.Software]
            });
        }
        else
        {
            builder = builder.WithInterFont();
        }

        return builder;
    }
}

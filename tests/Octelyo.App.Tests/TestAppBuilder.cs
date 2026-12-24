using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Octelyo.App.Tests.TestAppBuilder))]

namespace Octelyo.App.Tests;

public sealed class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Octelyo.App.App>()
            .UseSkia()
            .UseHarfBuzz()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false
            });
}

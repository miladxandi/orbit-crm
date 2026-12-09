using Foundation;
using UIKit;

namespace Orbit.Maui;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override bool FinishedLaunching(UIApplication app, NSDictionary? options)
    {
        var started = base.FinishedLaunching(app, options);

        // iOS paints the clock itself, so the palette the page chose has to reach the scene: overriding the
        // interface style keeps the status bar icons opposite to the band above the header, and makes the web
        // view's prefers-color-scheme agree with what the app is already showing.
        IosThemeSync.Start();

        return started;
    }
}

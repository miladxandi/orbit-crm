using Microsoft.AspNetCore.Components.WebView.Maui;
using Orbit.Maui.Components;

namespace Orbit.Maui;

/// <summary>
/// Built in code rather than MainPage.xaml on purpose: a XAML &lt;RootComponent&gt; makes the XAML generator
/// resolve a type the Razor generator has to emit first, and that ordering is not guaranteed between MAUI
/// bands. Here the page only has one child, so there is nothing to lose.
/// </summary>
public sealed class MainPage : ContentPage
{
    public MainPage()
    {
        var webView = new BlazorWebView { HostPage = "wwwroot/index.html" };
        webView.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Routes) });

        Content = webView;
    }
}

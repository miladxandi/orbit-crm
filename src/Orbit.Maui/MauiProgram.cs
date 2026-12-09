using Microsoft.Extensions.Logging;
using Orbit.ApiClient;
using Orbit.ApiClient.Auth;
using Orbit.Maui.Services;
using Orbit.Ui;
using Orbit.Ui.Services;

namespace Orbit.Maui;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
#if WINDOWS
		// An unpackaged exe gets its WebView2 profile next to the binary, so an install under Program Files
		// would have a standard user writing into a protected folder. The loader takes the folder from here.
		var webViewProfile = Path.Combine(
			Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
				Environment.SpecialFolderOption.Create), "Orbit", "WebView2");
		Directory.CreateDirectory(webViewProfile);
		Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", webViewProfile);
#endif

		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
			});

		builder.Services.AddMauiBlazorWebView();

		// The keychain before the client: AddOrbitApiClient only falls back to memory when no store exists.
		builder.Services.AddSingleton<ITokenStore>(DeviceTokenStore.Create());
		DeviceSettings.DropLegacyDefault();
		builder.Services.AddOrbitApiClient(DeviceSettings.ReadUrl());

		// Android paints its status bar over the web view, and the web view cannot see that height itself.
		// Registered before AddOrbitUi, whose silent default only applies when no host measured anything.
		builder.Services.AddSingleton<IPlatformInsets, NativeInsetsService>();

		// The page picks the palette; the activity has to make the status bar icons match the band it paints.
		builder.Services.AddSingleton<IThemeHost, NativeThemeHost>();

		// This install owns its server address, so the login screen shows and edits it.
		builder.Services.AddSingleton<IAppHost, NativeAppHost>();
		builder.Services.AddOrbitUi();

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}

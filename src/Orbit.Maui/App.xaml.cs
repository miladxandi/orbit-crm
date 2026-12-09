namespace Orbit.Maui;

// Qualified because Orbit.Application (the contracts project) would otherwise win this name lookup.
public partial class App : global::Microsoft.Maui.Controls.Application
{
	public App()
	{
		InitializeComponent();
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var window = new Window(new MainPage()) { Title = "اوربیت" };

		// On a desktop the app is a window people work in all day, not a phone stretched out.
		if (DeviceInfo.Idiom == DeviceIdiom.Desktop)
		{
			window.Width = 1440;
			window.Height = 900;
		}

		return window;
	}
}

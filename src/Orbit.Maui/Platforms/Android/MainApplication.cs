using Android.App;
using Android.Runtime;

namespace Orbit.Maui;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	protected override MauiApp CreateMauiApp()
	{
		try
		{
			return MauiProgram.CreateMauiApp();
		}
		catch (Exception ex)
		{
			// Dying here kills the app before any UI exists, and the Java-side FATAL EXCEPTION only carries
			// the outer TypeInitializationException. Log.ToString() keeps the inner exception that names the cause.
			Android.Util.Log.Error("OrbitStartup", ex.ToString());
			throw;
		}
	}
}

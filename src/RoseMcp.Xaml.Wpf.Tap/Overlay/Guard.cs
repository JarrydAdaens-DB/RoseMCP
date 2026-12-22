namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// Runs the overlay's own work on the app's UI thread so that a fault in it cannot end the app. Every handler
/// the overlay hangs on a WPF event, a window hook or the input pipeline runs inside somebody else's
/// dispatcher, where an exception that escapes is the app's unhandled exception, and most apps die of one.
/// A fault is logged and the work abandoned.
/// </summary>
internal static class Guard
{
	/// <summary>Runs <paramref name="work"/>, logging what <paramref name="what"/> names if it throws.</summary>
	public static void Run(string what, Action work)
	{
		try
		{
			work();
		}
		catch (Exception exception)
		{
			TapLog.Write($"The overlay's {what} failed, and the app goes on: {exception}");
		}
	}

	/// <summary>Runs <paramref name="work"/> and returns its answer, or <paramref name="fallback"/> if it throws.</summary>
	public static T Run<T>(string what, Func<T> work, T fallback)
	{
		try
		{
			return work();
		}
		catch (Exception exception)
		{
			TapLog.Write($"The overlay's {what} failed, and the app goes on: {exception}");
			return fallback;
		}
	}
}

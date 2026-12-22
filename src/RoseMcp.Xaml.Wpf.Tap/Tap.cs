using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// RoseMCP's WPF tap, as the diagnostics endpoint starts it: the endpoint the startup hook runs in the app
/// loads this assembly into a collectible context and calls <see cref="Start"/> with what the host sent, and
/// calls it again for every later session, since the same file stays loaded between them.
/// <para>
/// Both methods run on the endpoint's own thread, and neither waits on a UI thread: an app whose UI is busy
/// must not wedge the endpoint, which is how every later host gets in.
/// </para>
/// <para>
/// Built entirely in code, with no BAML and no dependency properties of its own, because it lives in a
/// collectible context: a dependency property registered from here is held by WPF's static registry for the
/// life of the process, and would keep the context from ever unloading.
/// </para>
/// </summary>
public static class Tap
{
	/// <summary>How long the tap tries to reach the host's pipe. The host waits about as long for the greeting.</summary>
	private static readonly TimeSpan ConnectBound = TimeSpan.FromSeconds(5);

	private static readonly object Gate = new();
	private static TapSession? _session;

	/// <summary>
	/// Starts a session for a host, from the startup data the endpoint was handed: <c>workDir|pipeName|key</c>.
	/// Any earlier session is ended first. Returns once the host has been greeted, and throws, so the endpoint
	/// says why to the host, when the data is malformed or the pipe cannot be reached. The toolbar is put up on
	/// the app's UI thread afterwards, without waiting, unless an earlier session already put it up.
	/// </summary>
	public static void Start(string startupData)
	{
		var parts = startupData.Split('|');
		if (parts.Length < 3 || parts[1].Length == 0)
		{
			throw new ArgumentException($"The WPF tap needs 'workDir|pipeName|key' to start, and was given '{startupData}'.", nameof(startupData));
		}

		TapLog.UseFolder(parts[0]);

		lock (Gate)
		{
			EndSession();

			try
			{
				_session = TapSession.Connect(parts[1], parts[2], ConnectBound);
				TapLog.Write($"Connected to {parts[1]} and greeted, on .NET {Environment.Version}.");
				TapOverlay.Install();
			}
			catch (Exception exception)
			{
				TapLog.Write($"Could not connect to {parts[1]}: {exception}");
				throw;
			}
		}
	}

	/// <summary>
	/// Stops this copy of the tap, as the endpoint does before it unloads it to load another: ends the session,
	/// closes the pipe, takes the overlay down and closes every window the tap put up. Safe to call at any time,
	/// as often as wanted.
	/// </summary>
	public static void Stop()
	{
		lock (Gate) EndSession();

		TapOverlay.Shutdown();
		TapSurfaces.CloseAll();
		TapLog.Write("Stopped.");
		TapLog.UseFolder(string.Empty);
	}

	private static void EndSession()
	{
		if (_session is not { } session) return;

		_session = null;
		session.End();
		session.Dispose();
	}
}

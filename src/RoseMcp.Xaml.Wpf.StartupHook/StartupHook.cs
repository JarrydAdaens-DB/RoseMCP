using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using RoseMcp.Tap.Endpoint;
using RoseMcp.Tap.Protocol;

/// <summary>
/// What a RoseMCP host has the .NET runtime run inside a WPF app it is inspecting: starts the tap
/// contract's diagnostics endpoint on <c>rosemcp-wpf-{pid}</c>, through which the host then loads the WPF
/// tap. The runtime finds this type by its exact name, in no namespace, and calls
/// <see cref="Initialize"/> once per time a hook is applied, from diagnostics IPC's
/// <c>ApplyStartupHook</c> on a running app or from <c>DOTNET_STARTUP_HOOKS</c> at launch.
/// <para>
/// It lives in the app's default load context for the life of the process, because nothing can unload
/// that context, so it holds as little as possible: the endpoint, and nothing of WPF. The tap is the part
/// that knows WPF, and the endpoint loads it into a collectible context of its own, so a rebuilt tap
/// replaces the old one without the app restarting.
/// </para>
/// <para>
/// The host applies the hook from a folder named for its content under one staging root, never from an
/// install folder, because every app it was applied to holds the file open for good and a deploy could
/// not overwrite it. So the endpoint loads taps from anywhere under that root, the hook's folder's
/// parent, rather than from the hook's own folder: an app that took the hook from one RoseMCP build keeps
/// its endpoint when a later build stages its tap beside a hook of its own.
/// </para>
/// </summary>
public static class StartupHook
{
	private const string LoadsCode = "The endpoint loads the tap by path and calls it by name.";

	/// <summary>The endpoint's pipe, with <c>{pid}</c> for the app's process id. The host connects to the same name.</summary>
	private const string EndpointPattern = "rosemcp-wpf-{pid}";

	/// <summary>Past this size the log is started again, so an app inspected for months does not grow it without bound.</summary>
	private const long LogLimit = 1024 * 1024;

	private static readonly object Gate = new();
	private static TapEndpoint? _endpoint;
	private static bool _initialised;

	/// <summary>
	/// Starts the endpoint, once however often the hook is applied, and returns at once: the runtime calls
	/// this on its diagnostics thread, and the host's request waits for it.
	/// </summary>
	[RequiresUnreferencedCode(LoadsCode)]
	[RequiresDynamicCode(LoadsCode)]
	public static void Initialize()
	{
		lock (Gate)
		{
			if (_initialised)
			{
				Log($"Applied again; the endpoint is already listening on {_endpoint?.PipeName ?? "nothing"}.");
				return;
			}

			_initialised = true;

			try
			{
				var hookFolder = Path.GetDirectoryName(typeof(StartupHook).Assembly.Location) ?? string.Empty;
				var tapRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(hookFolder)) ?? hookFolder;
				var pipe = EndpointWire.PipeName(EndpointPattern, Environment.ProcessId);

				_endpoint = TapEndpoint.Start(pipe, "WPF", WpfVersion(), line => Log("endpoint: " + line), [tapRoot]);
				Log($"Listening on {pipe} for taps under {tapRoot}, on .NET {Environment.Version}.");
			}
			catch (Exception exception)
			{
				// Said, because the host sees only an endpoint that never appeared and would otherwise have
				// nothing to tell it why.
				Log($"Could not start the endpoint: {exception}");
			}
		}
	}

	/// <summary>
	/// The version of the WPF the app runs, read from the assembly already loaded rather than by naming a
	/// WPF type, so the hook takes no reference on WPF and loads nothing the app has not.
	/// </summary>
	private static string WpfVersion()
	{
		var framework = AppDomain.CurrentDomain.GetAssemblies()
			.FirstOrDefault(assembly => string.Equals(assembly.GetName().Name, "PresentationFramework", StringComparison.OrdinalIgnoreCase));

		return framework?.GetName().Version?.ToString() ?? Environment.Version.ToString();
	}

	/// <summary>
	/// One line in <c>%TEMP%\RoseMcp.Xaml.Wpf.StartupHook.log</c>, which every app shares and every line names
	/// its process in. Never throws: a hook that cannot log still starts its endpoint.
	/// </summary>
	private static void Log(string message)
	{
		try
		{
			var path = Path.Combine(Path.GetTempPath(), "RoseMcp.Xaml.Wpf.StartupHook.log");
			var file = new FileInfo(path);
			if (file.Exists && file.Length > LogLimit) file.Delete();

			var line = string.Create(
				CultureInfo.InvariantCulture,
				$"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [pid {Environment.ProcessId}] {message}{Environment.NewLine}");

			using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
			using var writer = new StreamWriter(stream);
			writer.Write(line);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
		}
	}
}

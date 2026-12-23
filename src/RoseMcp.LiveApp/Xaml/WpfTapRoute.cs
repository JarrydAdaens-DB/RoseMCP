using System.Diagnostics;
using System.IO.Pipes;

using RoseMcp.Contracts;
using RoseMcp.Settings;
using RoseMcp.Tap.Protocol;

namespace RoseMcp.LiveApp.Xaml;

/// <summary>
/// How RoseMCP's WPF tap gets into a running WPF app: the steps before the tap contract's endpoint route, which
/// <see cref="XamlProviderSession"/> then takes exactly as it does for a dropped-in tap.
/// <para>
/// WPF has no native diagnostics endpoint to inject through, so the host asks the .NET runtime to apply a startup
/// hook (<c>RoseMcp.Xaml.Wpf.StartupHook</c>) over diagnostics IPC; the hook starts the contract's endpoint on
/// <c>rosemcp-wpf-{pid}</c>, and the endpoint loads the tap (<c>RoseMcp.Xaml.Wpf.Tap</c>) into a collectible
/// context of its own. The hook and the endpoint live as long as the app, so a later session finds the endpoint
/// listening and applies nothing.
/// </para>
/// <para>
/// Both files are copied to a folder named for their content before anything is applied, because every app the
/// hook was applied to holds it open for good: applied from the install folder, it would make the next deploy fail
/// to overwrite it. The tap itself is read into memory by the endpoint and never held open.
/// </para>
/// </summary>
internal static class WpfTapRoute
{
	/// <summary>The tap's name in a sentence, which is also the framework its endpoint announces.</summary>
	public const string Name = "WPF";

	/// <summary>The endpoint the startup hook starts, with <c>{pid}</c> for the app's process id.</summary>
	public const string EndpointPattern = "rosemcp-wpf-{pid}";

	/// <summary>The type the endpoint starts the tap through.</summary>
	public const string EntryType = "RoseMcp.Xaml.Wpf.Tap.Tap";

	/// <summary>The startup hook's project, which is also its file's name.</summary>
	public const string HookProject = "RoseMcp.Xaml.Wpf.StartupHook";

	/// <summary>The tap's project, which is also its file's name.</summary>
	public const string TapProject = "RoseMcp.Xaml.Wpf.Tap";

	// Set by the first sweep in this host, so a host serving many sessions sweeps once rather than on every load.
	private static int _swept;

	/// <summary>
	/// Why the WPF tap cannot be loaded into process <paramref name="pid"/> on its runtime, or null when it can.
	/// The rule is <see cref="WpfRuntimeGate"/>'s; what is here is reading the target.
	/// </summary>
	public static string? RuntimeRefusal(int pid)
	{
		int? major = null;
		if (XamlStackProbe.ModulePath(pid, "coreclr.dll") is { } coreclr)
		{
			try
			{
				major = FileVersionInfo.GetVersionInfo(coreclr).ProductMajorPart;
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
			}
		}

		return WpfRuntimeGate.Refuse(XamlStackProbe.LoadedModules(pid), major);
	}

	/// <summary>The startup hook and the tap where this host finds them, or the sentence naming the one it could not.</summary>
	public static (string? Hook, string? Tap, string? Missing) Resolve()
	{
		var configured = Environment.GetEnvironmentVariable(ManagedTapPath.OverrideVariable);
		var hook = ManagedTapPath.Resolve(new ManagedTapLookup(configured, AppContext.BaseDirectory, HookProject + ".dll", HookProject));
		var tap = ManagedTapPath.Resolve(new ManagedTapLookup(configured, AppContext.BaseDirectory, TapProject + ".dll", TapProject));

		var missing = hook is null ? HookProject : tap is null ? TapProject : null;
		return missing is null
			? (hook, tap, null)
			: (null, null, $"The WPF tap ({missing}.dll) was not found; build src/{missing}.");
	}

	/// <summary>
	/// Copies the hook and the tap into a folder under the staging root named for both files' content, unless it is
	/// there already, and returns where they now are. The same build always stages to the same folder, so a second
	/// session asks the endpoint for the same file and the endpoint starts the tap it already has. The folder's
	/// last-write time is set either way, which is what keeps another host's sweep off a folder in use.
	/// <para>
	/// The startup hook lets its endpoint load a tap from anywhere under the staging root, not only from its own
	/// folder, so an app that took the hook from one build is served the tap a later build stages.
	/// </para>
	/// </summary>
	public static (string Hook, string Tap) Stage(string hook, string tap)
	{
		var hookBytes = File.ReadAllBytes(hook);
		var tapBytes = File.ReadAllBytes(tap);
		var version = ManagedTapStaging.Version(hookBytes, tapBytes);

		var folder = Path.Combine(StagingRoot(), version);
		var stagedHook = Path.Combine(folder, Path.GetFileName(hook));
		var stagedTap = Path.Combine(folder, Path.GetFileName(tap));

		if (!File.Exists(stagedHook) || !File.Exists(stagedTap))
		{
			Directory.CreateDirectory(folder);
			WriteOnce(stagedTap, tapBytes);
			WriteOnce(stagedHook, hookBytes);
		}

		// Touched even when nothing was written, because another host's sweep spares a folder by its age: a reused
		// folder staged days ago could otherwise be swept between this and the hook being applied from it.
		Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);

		return (stagedHook, stagedTap);
	}

	/// <summary>
	/// Removes the staged folders of other builds whose hook no app has loaded, once per host process, and says how
	/// many went and how many were kept because something still holds their hook. <paramref name="current"/>, the
	/// folder this host has just staged to, always stays. Which folders are tried is
	/// <see cref="ManagedTapStaging.SweepCandidates"/>'s rule; what is here is touching the disk.
	/// <para>
	/// The hook goes first, because the operating system refuses to delete it while any process has it loaded:
	/// refused, the folder is in use and is kept whole. Never throws: a folder that cannot be removed costs only
	/// itself, and a sweep is never a reason to refuse a tap.
	/// </para>
	/// </summary>
	public static (int Removed, int InUse) SweepStaged(string current)
	{
		if (Interlocked.Exchange(ref _swept, 1) == 1) return (0, 0);

		var removed = 0;
		var inUse = 0;
		try
		{
			var root = StagingRoot();
			if (!Directory.Exists(root)) return (0, 0);

			var candidates = ManagedTapStaging.SweepCandidates(
				Directory.EnumerateDirectories(root), current, Directory.GetLastWriteTimeUtc, DateTime.UtcNow);

			foreach (var folder in candidates)
			{
				try
				{
					var stagedHook = Path.Combine(folder, HookProject + ".dll");
					if (File.Exists(stagedHook)) File.Delete(stagedHook);

					Directory.Delete(folder, recursive: true);
					removed++;
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
				{
					inUse++;
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
		}

		return (removed, inUse);
	}

	/// <summary>
	/// Where staged copies go: <c>BinaryVibrance/RoseMCP/wpf-tap</c> under local application data, or under the
	/// folder <see cref="RoseSettingsFile.LocalAppDataVariable"/> names. That is inside the install where RoseMCP is
	/// installed to its default folder, so <c>Clear-InstallPayload</c> names it among the folders it keeps. Not under the
	/// temporary folder, which a cleanup empties under a running app.
	/// </summary>
	public static string StagingRoot()
	{
		var configured = Environment.GetEnvironmentVariable(RoseSettingsFile.LocalAppDataVariable);
		var localAppData = configured is { Length: > 0 } ? configured : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
		if (localAppData.Length == 0) localAppData = Path.GetTempPath();

		return Path.Combine(localAppData, "BinaryVibrance", "RoseMCP", ManagedTapPath.InstallFolder);
	}

	/// <summary>The endpoint's pipe in process <paramref name="pid"/>.</summary>
	public static string EndpointPipe(int pid) => EndpointWire.PipeName(EndpointPattern, pid);

	/// <summary>
	/// Asks the runtime in process <paramref name="pid"/> to apply the startup hook at <paramref name="hookPath"/>,
	/// waiting no longer than <paramref name="bound"/>. Returns null once the runtime has run it, or the sentence
	/// saying why it did not.
	/// <para>
	/// Bounded because the runtime does not answer a target the debugger holds stopped until it runs again, and an
	/// unbounded wait is a tool call that never returns.
	/// </para>
	/// </summary>
	public static string? ApplyHook(int pid, string hookPath, TimeSpan bound)
	{
		var pipeName = DiagnosticsIpc.PipeName(pid);
		if (!TapEndpointClient.Listening(pipeName))
		{
			return $"Process {pid} has no diagnostics pipe ({pipeName}), so the WPF tap's startup hook cannot be applied to it. "
				+ "The app runs with DOTNET_EnableDiagnostics=0 or DOTNET_EnableDiagnostics_IPC=0.";
		}

		using var expiry = new CancellationTokenSource(bound);
		try
		{
			using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
			pipe.ConnectAsync(expiry.Token).GetAwaiter().GetResult();
			pipe.WriteAsync(DiagnosticsIpc.ApplyStartupHook(hookPath), expiry.Token).AsTask().GetAwaiter().GetResult();

			var header = new byte[DiagnosticsIpc.HeaderSize];
			pipe.ReadExactlyAsync(header, expiry.Token).AsTask().GetAwaiter().GetResult();
			if (DiagnosticsIpc.MessageSize(header) is not { } size)
			{
				return $"The runtime in process {pid} answered on {pipeName} with something that is not a diagnostics reply.";
			}

			var message = new byte[size];
			header.CopyTo(message, 0);
			pipe.ReadExactlyAsync(message.AsMemory(DiagnosticsIpc.HeaderSize), expiry.Token).AsTask().GetAwaiter().GetResult();

			return DiagnosticsIpc.ReadReply(message) switch
			{
				{ Accepted: true } => null,
				{ HResult: var hresult } => $"The runtime in process {pid} refused to apply the WPF tap's startup hook from {hookPath} "
					+ $"(0x{hresult:x8}).",
				null => $"The runtime in process {pid} answered the startup hook request with a reply this host does not recognise.",
			};
		}
		catch (OperationCanceledException)
		{
			return XamlChannelBounds.TimedOut($"the .NET runtime's diagnostics pipe {pipeName}, applying the WPF tap's startup hook", bound)
				+ " The runtime answers only while the app runs, so a target stopped in a debugger, or one whose threads are "
				+ "wedged, never does.";
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EndOfStreamException)
		{
			return $"Could not apply the WPF tap's startup hook over {pipeName}: {exception.Message}";
		}
	}

	/// <summary>
	/// Waits up to <paramref name="bound"/> for the endpoint the startup hook starts to appear in process
	/// <paramref name="pid"/>. Null once it listens, or the sentence naming why it may not have.
	/// </summary>
	public static string? WaitForEndpoint(int pid, TimeSpan bound)
	{
		var pipe = EndpointPipe(pid);
		var deadline = DateTime.UtcNow + bound;
		while (true)
		{
			if (TapEndpointClient.Listening(pipe)) return null;
			if (DateTime.UtcNow >= deadline) break;

			Thread.Sleep(100);
		}

		return XamlChannelBounds.TimedOut("the WPF diagnostics endpoint, after applying the startup hook", bound)
			+ $" The runtime accepted the hook but nothing listened on {pipe}. Startup hooks do not run in an app published "
			+ "trimmed, which turns StartupHookSupport off; the hook's own log, RoseMcp.Xaml.Wpf.StartupHook.log in the "
			+ "temporary folder, says whether it ran.";
	}

	/// <summary>The tap as the endpoint route takes it, from the in-box constants and where it was staged.</summary>
	public static DroppedInTap Tap(string stagedTap) => new()
	{
		Name = Name,
		Module = "PresentationFramework.dll",
		Endpoint = EndpointPattern,
		EntryType = EntryType,
		Protocol = TapGreeting.ProtocolVersion,
		AssemblyPath = stagedTap,
	};

	/// <summary>
	/// Writes <paramref name="path"/> through a temporary file and a move, so a second host staging the same
	/// version at the same moment never finds half a file. A file already there is left as it is: its content is
	/// the version the folder is named for, and the hook in it may be held open by an app.
	/// </summary>
	private static void WriteOnce(string path, byte[] bytes)
	{
		if (File.Exists(path)) return;

		var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		File.WriteAllBytes(temporary, bytes);
		try
		{
			File.Move(temporary, path);
		}
		catch (IOException) when (File.Exists(path))
		{
			File.Delete(temporary);
		}
	}
}

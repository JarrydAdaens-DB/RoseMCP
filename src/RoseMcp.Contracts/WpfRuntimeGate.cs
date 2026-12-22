namespace RoseMcp.Contracts;

/// <summary>
/// Whether the WPF tap can be loaded into a WPF app, decided from the runtime the app runs: the tap gets in
/// through a startup hook the runtime applies to a running process, which only .NET 8 and later can do.
/// <para>
/// Here rather than beside the live-app host because the host is <c>net11.0-windows</c> and no unit test can
/// reach it; what the host knows about the target -- its loaded modules and the version of its
/// <c>coreclr.dll</c> -- is passed in.
/// </para>
/// </summary>
public static class WpfRuntimeGate
{
	/// <summary>The first .NET whose runtime applies a startup hook to a process already running.</summary>
	public const int MinimumMajor = 8;

	/// <summary>
	/// Why the WPF tap cannot be loaded into a target with these <paramref name="loadedModules"/>, or null when it
	/// can. <paramref name="coreClrMajor"/> is the major version of the target's <c>coreclr.dll</c>, or null where it
	/// has none or the version could not be read.
	/// <para>
	/// .NET Framework is refused by its <c>clr.dll</c> whatever else is loaded, because Visual Studio and other
	/// Framework WPF apps load the same native WPF image .NET's WPF does. A target with no <c>coreclr.dll</c> and no
	/// <c>clr.dll</c> is a single-file app, whose runtime is linked into its executable; it is let through, and an
	/// old one answers the hook request with an error the host reports.
	/// </para>
	/// </summary>
	public static string? Refuse(IReadOnlyList<string> loadedModules, int? coreClrMajor)
	{
		var framework = loadedModules.Any(module => string.Equals(module, "clr.dll", StringComparison.OrdinalIgnoreCase));
		if (framework)
		{
			return "This is a .NET Framework WPF app. The WPF tap serves .NET 8 or later, and the debugger attaches only to CoreCLR.";
		}

		if (coreClrMajor is { } major && major < MinimumMajor)
		{
			var name = major < 5 ? $".NET Core {major}" : $".NET {major}";
			return $"This WPF app runs {name}. Attaching the WPF tap needs .NET {MinimumMajor} or later, which can apply a startup "
				+ "hook to a running process.";
		}

		return null;
	}
}

namespace RoseMcp.Contracts;

/// <summary>
/// Where a live-app host finds a file of a managed tap, the WPF tap's startup hook or the tap itself: a folder an
/// override names, the install's <c>wpf-tap</c> folder beside the per-architecture host folders, or the
/// repository's own build output.
/// <para>
/// The sibling of <see cref="XamlProviderPath"/>, and here for the same reason: the host is
/// <c>net11.0-windows</c> and no test can reach a resolver that lives there. It has no architecture to choose,
/// because a managed tap is AnyCPU and one file serves every host.
/// </para>
/// </summary>
public static class ManagedTapPath
{
	/// <summary>The variable naming a folder that holds the managed tap's files, ahead of every other place.</summary>
	public const string OverrideVariable = "ROSEMCP_WPF_TAP";

	/// <summary>The install's folder for the managed taps, beside the per-architecture host folders.</summary>
	public const string InstallFolder = "wpf-tap";

	/// <summary>The target framework the managed taps are built for, which names their folder under <c>bin</c>.</summary>
	public const string TargetFramework = "net8.0-windows";

	/// <summary>The file, or null when none of the three places has it, which the caller reports rather than faults on.</summary>
	public static string? Resolve(ManagedTapLookup lookup)
	{
		if (!string.IsNullOrWhiteSpace(lookup.Configured))
		{
			var configured = Path.Combine(lookup.Configured, lookup.FileName);
			if (File.Exists(configured)) return Path.GetFullPath(configured);
		}

		var installed = Path.GetFullPath(Path.Combine(lookup.BaseDirectory, "..", InstallFolder, lookup.FileName));
		if (File.Exists(installed)) return installed;

		// The development fallback, last for the reason XamlProviderPath gives: an install finding a checkout's
		// build output first would load whatever was last compiled there.
		if (RepositoryRoot(lookup.BaseDirectory) is not { } root) return null;

		var bin = Path.Combine(root, "src", lookup.ProjectName, "bin");
		if (!Directory.Exists(bin)) return null;

		return Directory.EnumerateFiles(bin, lookup.FileName, SearchOption.AllDirectories)
			.Where(path => string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), TargetFramework, StringComparison.OrdinalIgnoreCase))
			.OrderByDescending(File.GetLastWriteTimeUtc)
			.FirstOrDefault();
	}

	private static string? RepositoryRoot(string from)
	{
		var directory = new DirectoryInfo(from);
		while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RoseMcp.slnx")))
		{
			directory = directory.Parent;
		}

		return directory?.FullName;
	}
}

/// <summary>What <see cref="ManagedTapPath.Resolve"/> needs to decide.</summary>
/// <param name="Configured">A folder an override names, which wins when it holds the file.</param>
/// <param name="BaseDirectory">The host's own directory, which the published layout hangs off.</param>
/// <param name="FileName">The file wanted: the startup hook's or the tap's.</param>
/// <param name="ProjectName">Its project directory under <c>src</c>, for the repository fallback.</param>
public sealed record ManagedTapLookup(string? Configured, string BaseDirectory, string FileName, string ProjectName);

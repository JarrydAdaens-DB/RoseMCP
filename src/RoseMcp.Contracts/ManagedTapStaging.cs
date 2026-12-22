using System.Security.Cryptography;

namespace RoseMcp.Contracts;

/// <summary>
/// How the WPF tap's staged copies are named, and which of them a live-app host may remove.
/// <para>
/// A host copies the startup hook and the tap into a folder under the staging root named for both files'
/// content before it applies anything, because every app the hook was applied to holds that file open for
/// good. One folder appears for every RoseMCP build that served a WPF app, so without a sweep they
/// accumulate, a copy of both assemblies per build, for as long as RoseMCP is used.
/// </para>
/// <para>
/// What may go is decided here and acted on by the host. A folder in use cannot be told from its name or
/// its age: the hook in it stays loaded for the life of every app that took it, however old the folder.
/// The host tells by deleting the hook first, which the operating system refuses while any process has it
/// loaded, and keeps the folder when it is refused. That an app took the hook from a folder and the folder
/// then went costs it nothing, because the hook's endpoint loads taps from anywhere under the staging root
/// and every host sends the tap it has just staged.
/// </para>
/// <para>
/// Here rather than beside the host because there it would be internal to <c>RoseMcp.LiveApp</c>, where the
/// unit suite does not reach, as <see cref="SandboxSweep"/> is for the same reason.
/// </para>
/// </summary>
public static class ManagedTapStaging
{
	/// <summary>The length of a staged folder's name: the leading hex digits of the content hash.</summary>
	public const int VersionLength = 16;

	/// <summary>
	/// How recently a folder must have been written to be left alone whether or not anything has its hook
	/// loaded. Another host may have staged it a moment ago and not yet applied it, and a folder swept in
	/// that window is a startup hook the runtime cannot find. Staging and applying are seconds apart; an hour
	/// is far beyond that and costs only one more folder kept until a later sweep.
	/// </summary>
	public static TimeSpan Grace { get; } = TimeSpan.FromHours(1);

	/// <summary>
	/// The folder name for a build of the hook and the tap: the first <see cref="VersionLength"/> hex digits,
	/// lower case, of the SHA-256 of both files' bytes in that order. The same build always stages to the
	/// same folder, so a second session asks the endpoint for the file it already has.
	/// </summary>
	public static string Version(ReadOnlySpan<byte> hook, ReadOnlySpan<byte> tap)
	{
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		hash.AppendData(hook);
		hash.AppendData(tap);

		return Convert.ToHexString(hash.GetHashAndReset())[..VersionLength].ToLowerInvariant();
	}

	/// <summary>Whether <paramref name="name"/> is a folder <see cref="Version"/> names, and so one a sweep may consider.</summary>
	public static bool IsVersion(string name) =>
		name.Length == VersionLength && name.All(character => char.IsAsciiDigit(character) || character is >= 'a' and <= 'f');

	/// <summary>
	/// The folders out of <paramref name="folders"/> the host may try to remove: each named as a staged version,
	/// other than <paramref name="current"/>, and last written before <see cref="Grace"/> ago. Whether one is
	/// removed is still the host's to find out, by deleting its hook first.
	/// </summary>
	/// <param name="folders">Each folder under the staging root, by full path.</param>
	/// <param name="current">The folder this host has just staged to, which it is about to apply from.</param>
	/// <param name="lastWriteUtc">When a folder was last written. May throw; the folder is then kept.</param>
	/// <param name="nowUtc">The time to measure <see cref="Grace"/> back from.</param>
	public static IReadOnlyList<string> SweepCandidates(
		IEnumerable<string> folders,
		string current,
		Func<string, DateTime> lastWriteUtc,
		DateTime nowUtc)
	{
		var currentName = Path.GetFileName(Path.TrimEndingDirectorySeparator(current));
		var candidates = new List<string>();

		foreach (var folder in folders)
		{
			var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
			if (!IsVersion(name)) continue;
			if (string.Equals(name, currentName, StringComparison.OrdinalIgnoreCase)) continue;

			DateTime written;
			try
			{
				written = lastWriteUtc(folder).ToUniversalTime();
			}
			catch (Exception)
			{
				continue;
			}

			var settled = written <= nowUtc.ToUniversalTime() - Grace;
			if (settled) candidates.Add(folder);
		}

		return candidates;
	}
}

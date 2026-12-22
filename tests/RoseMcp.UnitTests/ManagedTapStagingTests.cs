using RoseMcp.Contracts;

namespace RoseMcp.UnitTests;

/// <summary>
/// How the WPF tap's staged folders are named, and which of them a host may try to remove: only folders a
/// stage names, never the one the host has just staged to, and only once they have settled.
/// </summary>
public sealed class ManagedTapStagingTests
{
	private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

	private static readonly string Root = Path.Combine(Path.GetTempPath(), "wpf-tap");

	/// <summary>
	/// The same two files always name the same folder, and different bytes in either name another, so a second
	/// session stages nowhere new and a rebuilt hook or tap never lands on top of one an app holds.
	/// </summary>
	[Test]
	public void Names_a_build_by_both_files_content()
	{
		byte[] hook = [1, 2, 3];
		byte[] tap = [4, 5, 6];

		var version = ManagedTapStaging.Version(hook, tap);

		version.Length.ShouldBe(ManagedTapStaging.VersionLength);
		ManagedTapStaging.IsVersion(version).ShouldBeTrue();
		ManagedTapStaging.Version(hook, tap).ShouldBe(version);
		ManagedTapStaging.Version(hook, [4, 5, 7]).ShouldNotBe(version);
		ManagedTapStaging.Version([1, 2, 4], tap).ShouldNotBe(version);
	}

	/// <summary>
	/// Only a folder a stage could have made is ever considered. Anything else under the root is somebody's, and
	/// a sweep that deleted it would be deleting what it does not know.
	/// </summary>
	[Test]
	[Arguments("0123456789abcdef", true)]
	[Arguments("0123456789ABCDEF", false)]
	[Arguments("0123456789abcde", false)]
	[Arguments("0123456789abcdef0", false)]
	[Arguments("0123456789abcdeg", false)]
	[Arguments("logs", false)]
	public void Recognises_only_the_names_a_stage_gives(string name, bool expected)
	{
		ManagedTapStaging.IsVersion(name).ShouldBe(expected);
	}

	/// <summary>
	/// Old folders of other builds are candidates; the folder this host has just staged to is not, however old
	/// it is, because it is about to apply the hook in it.
	/// </summary>
	[Test]
	public void Offers_old_folders_of_other_builds_and_never_the_current_one()
	{
		var current = Folder("aaaaaaaaaaaaaaaa");
		var old = Folder("bbbbbbbbbbbbbbbb");

		var candidates = ManagedTapStaging.SweepCandidates([current, old], current, _ => Now.AddDays(-30), Now);

		candidates.ShouldBe([old]);
	}

	/// <summary>
	/// A folder written within the grace period stays, whether or not its hook is loaded: another host may have
	/// staged it a moment ago and be about to apply it.
	/// </summary>
	[Test]
	public void Leaves_a_folder_written_within_the_grace_period()
	{
		var fresh = Folder("cccccccccccccccc");
		var settled = Folder("dddddddddddddddd");
		var written = new Dictionary<string, DateTime>
		{
			[fresh] = Now - ManagedTapStaging.Grace + TimeSpan.FromMinutes(1),
			[settled] = Now - ManagedTapStaging.Grace - TimeSpan.FromMinutes(1),
		};

		var candidates = ManagedTapStaging.SweepCandidates(written.Keys, Folder("aaaaaaaaaaaaaaaa"), folder => written[folder], Now);

		candidates.ShouldBe([settled]);
	}

	/// <summary>
	/// A folder whose age cannot be read is kept, and costs only itself: the rest are still decided.
	/// </summary>
	[Test]
	public void Keeps_a_folder_it_cannot_ask_about_and_decides_the_rest()
	{
		var unreadable = Folder("eeeeeeeeeeeeeeee");
		var old = Folder("ffffffffffffffff");

		var candidates = ManagedTapStaging.SweepCandidates(
			[unreadable, old],
			Folder("aaaaaaaaaaaaaaaa"),
			folder => folder == unreadable ? throw new IOException("gone") : Now.AddDays(-1),
			Now);

		candidates.ShouldBe([old]);
	}

	/// <summary>
	/// Folders that are not staged versions are passed over even when old, and the current folder is matched by
	/// name whatever separator its path ends with.
	/// </summary>
	[Test]
	public void Passes_over_folders_a_stage_did_not_make()
	{
		var current = Folder("aaaaaaaaaaaaaaaa");

		var candidates = ManagedTapStaging.SweepCandidates(
			[Folder("notes"), Folder("0123"), current],
			current + Path.DirectorySeparatorChar,
			_ => Now.AddDays(-30),
			Now);

		candidates.ShouldBeEmpty();
	}

	private static string Folder(string name) => Path.Combine(Root, name);
}

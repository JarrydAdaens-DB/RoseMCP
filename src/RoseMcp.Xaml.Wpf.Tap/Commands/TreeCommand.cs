using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>tree</c>: every element of every root the app has open, one <see cref="TapRows.Tree"/> row each, read
/// now rather than from a list kept since the last read.
/// <para>
/// An app with nothing open answers a single newline, never an empty reply: an empty reply is how a host is
/// told a command was not served, and it reads as a lost message rather than an empty tree.
/// </para>
/// </summary>
internal sealed class TreeCommand : TapCommand
{
	public override string Verb => TapCommands.Tree;

	public override string Serve(TapRequest request)
	{
		var rows = TapVisualTree.Snapshot().SnapshotRows(out var written);
		TapLog.Write($"Served {written} element(s) of the visual tree.");

		return written == 0 ? "\n" : rows;
	}
}

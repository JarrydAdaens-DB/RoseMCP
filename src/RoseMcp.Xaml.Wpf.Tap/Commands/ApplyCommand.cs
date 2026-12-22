using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>apply\n{command}\n{command}...</c>: a batch of live edits, one command per line, answered with one
/// <see cref="TapRows.ApplyResult"/> row per command in the order sent. Declares every edit kind the host sends:
/// a property set or cleared, attached properties included; an element added, built from <c>CreateInstance</c>
/// steps with its properties and nested children; an element removed; and a keyed resource replaced.
/// <para>
/// The tree is read once for the batch and every command resolves against that read, on the UI thread that owns
/// the first element the batch names (<see cref="TapEdits"/> says why both). What the batch changed on elements
/// already in the app goes to <see cref="TapChanges"/> in the same dispatch, so a change mark drawn at once is drawn
/// against the tree the edits just made.
/// </para>
/// <para>
/// An empty batch is answered with a newline, never an empty reply: an empty reply is how a host is told a command
/// was not served.
/// </para>
/// </summary>
internal sealed class ApplyCommand : TapCommand
{
	public override string Verb => TapCommands.Apply;

	public override IEnumerable<string> Capabilities =>
	[
		$"{TapCommands.Apply}:{TapCommands.SetProperty}",
		$"{TapCommands.Apply}:{TapCommands.ClearProperty}",
		$"{TapCommands.Apply}:{TapCommands.AddChild}",
		$"{TapCommands.Apply}:{TapCommands.RemoveChild}",
		$"{TapCommands.Apply}:{TapCommands.SetResource}",
	];

	public override string Serve(TapRequest request)
	{
		var commands = request.Arguments
			.Split('\n')
			.Select(line => TapRows.ReadCommand(line.TrimEnd('\r')))
			.OfType<TapApplyCommand>()
			.ToList();

		if (commands.Count == 0) return "\n";

		string rows;
		try
		{
			var tree = TapVisualTree.Snapshot();
			var dispatcher = TapEdits.DispatcherFor(tree, commands);

			rows = UiThread.Run(dispatcher, () =>
			{
				var edits = new TapEdits(tree, dispatcher);
				var answer = edits.Apply(commands);
				TapChanges.Record(edits.Changes);
				return answer;
			});
		}
		catch (UiThreadBusyException busy)
		{
			TapLog.Write($"Withdrew {commands.Count} command(s) unapplied: {busy.Message}.");
			return Withdrawn(commands, busy);
		}

		TapLog.Write($"Applied {commands.Count} command(s).");
		return rows.Length == 0 ? "\n" : rows;
	}

	/// <summary>
	/// A result row for every command of a batch the UI thread never started, each saying it was not applied and
	/// why. Answered rather than left empty, because an empty reply reads as a batch that may have landed, and this
	/// one certainly did not: the work was withdrawn before any of it ran, so the edit can be made again.
	/// </summary>
	private static string Withdrawn(List<TapApplyCommand> commands, UiThreadBusyException busy)
	{
		return string.Concat(commands.Select(command => TapRows.ApplyResult(command, busy.Message, 0, string.Empty) + "\n"));
	}
}

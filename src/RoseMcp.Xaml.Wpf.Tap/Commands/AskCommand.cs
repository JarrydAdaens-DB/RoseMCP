using System.Globalization;

using RoseMcp.Tap.Protocol;

using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>ask &lt;seen&gt;</c>: the last press of the toolbar's Ask chip, or <c>none</c>. Answered here on the pipe's
/// thread, from <see cref="AskLatch"/> and its own lock, without the app's UI thread: the host asks once a second,
/// and holds the pipe while it does. The argument is the press the host already holds, so a press it has
/// collected stops lighting the chip -- the one part of this that does need the UI thread, posted and never waited
/// on, and only on the read that changes it.
/// <para>
/// Owns forgetting the press, too: a session that ends takes its question with it, as the in-box tap's
/// <c>EndSession</c> does, and the chip goes back to rest.
/// </para>
/// </summary>
internal sealed class AskCommand : TapCommand
{
	public override string Verb => TapCommands.Ask;

	public override string Serve(TapRequest request)
	{
		var argument = request.Arguments.Trim();
		var seen = long.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;

		var reply = AskLatch.Current.Reply(seen, out var arrived);
		if (arrived) AskTool.Relight();

		return reply;
	}

	public override void EndSession()
	{
		AskLatch.Current.Forget();
		AskTool.Relight();
	}
}

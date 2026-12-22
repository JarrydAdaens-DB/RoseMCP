using RoseMcp.Tap.Protocol;

using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>changes on|off</c>: the same switch as the toolbar's Changes chip, reached from a window. Answered with where
/// the switch is afterwards, <c>on</c> or <c>off</c>, because that is what a window's toggle should show. Anything
/// but <c>on</c> turns it off, which is the direction that leaves less drawn over somebody's app.
/// <para>
/// Owns forgetting what the session changed, too: when a session ends, every change mark comes off the app, while
/// the switch keeps its position for the next session, as the native taps' <c>ForgetChanges</c> leaves it.
/// </para>
/// </summary>
internal sealed class ChangesCommand : TapCommand
{
	public override string Verb => TapCommands.Changes;

	public override string Serve(TapRequest request)
	{
		var wanted = request.Text.Trim() == $"{TapCommands.Changes} on";

		var shown = TapOverlay.Run(_ =>
		{
			OverlayState.Current.ChangesShown = wanted;
			return OverlayState.Current.ChangesShown;
		});

		TapLog.Write($"Change marks {(shown ? "on" : "off")}.");
		return shown ? "on\n" : "off\n";
	}

	public override void EndSession() => TapChanges.Forget();
}

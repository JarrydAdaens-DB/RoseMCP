using RoseMcp.Tap.Protocol;
using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>selection</c>: everything the overlay knows about the pick in one reply, so the facts cannot describe a
/// state that never existed -- a <see cref="TapRows.SelectionHeader"/> row with the mode, Just my XAML, why the
/// last pick went away where it did, and whether changes are marked; then one <see cref="TapRows.Candidate"/>
/// row per element under the pick, topmost first. The host reports the first as the selection.
/// <para>
/// A pick whose element has left the tree is cleared before the reply is written, with the note the host shows,
/// so a removal no event reported is never reported as a live selection.
/// </para>
/// </summary>
internal sealed class SelectionCommand : TapCommand
{
	public override string Verb => TapCommands.Selection;

	public override string Serve(TapRequest request) => TapOverlay.Run(_ =>
	{
		var pick = Pick.Current;
		pick.ClearIfGone();

		var state = OverlayState.Current;
		return TapRows.SelectionHeader(state.ModeName, state.JustMyXaml, pick.GoneReason, state.ChangesShown) + "\n" + pick.Rows;
	});
}

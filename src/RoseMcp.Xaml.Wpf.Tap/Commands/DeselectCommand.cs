using RoseMcp.Tap.Protocol;
using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>deselect</c>: clears the pick, its mark and its record together, and answers <c>cleared</c>, or
/// <c>nothing</c> where nothing was picked, so a caller can tell the two apart. A deliberate deselect leaves no
/// note about why the pick went; the mode is left as it is.
/// </summary>
internal sealed class DeselectCommand : TapCommand
{
	public override string Verb => TapCommands.Deselect;

	public override string Serve(TapRequest request) =>
		TapOverlay.Run(_ => Pick.Current.Deselect()) ? "cleared\n" : "nothing\n";
}

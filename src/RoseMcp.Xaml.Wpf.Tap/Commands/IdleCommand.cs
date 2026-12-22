using RoseMcp.Tap.Protocol;
using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>idle</c>: leaves whichever pointer mode is armed, giving the app its clicks back, and answers <c>idle</c>.
/// The pick stays: keeping one and no longer capturing the pointer is a state somebody wants.
/// </summary>
internal sealed class IdleCommand : TapCommand
{
	public override string Verb => TapCommands.Idle;

	public override string Serve(TapRequest request)
	{
		TapOverlay.Run(overlay =>
		{
			PointerModes.GoIdle(overlay);
			return true;
		});

		return "idle\n";
	}
}

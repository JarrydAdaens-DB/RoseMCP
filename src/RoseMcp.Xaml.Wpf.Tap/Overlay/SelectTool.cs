using System.Windows.Input;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// Select: the pointer mode that picks an element by clicking it, and the chips that go with the pick -- Select
/// itself, Deselect and Just my XAML.
/// <para>
/// Armed, a press anywhere over the app -- any button, a pen, a touch -- picks the topmost element under it and
/// never reaches the app, then Select goes idle: picking is the end of the mode. The pick and its mark outlast
/// the mode. The machinery a mode shares -- the capture, the hover mark, the hit test -- is
/// <see cref="PointerModes"/>, <see cref="Pick"/> and <see cref="TapHitTest"/>, which Rulers uses as well.
/// </para>
/// </summary>
internal sealed class SelectTool : PointerModeTool
{
	public override PointerMode Mode => PointerMode.Select;

	public override string WireName => "pick";

	public override IEnumerable<KeyValuePair<ToolbarChipKind, ChipTool>> Chips =>
	[
		new(ToolbarChipKind.Select, new ChipTool { Clicked = () => OnOverlay(PointerModes.SelectChip) }),
		new(ToolbarChipKind.Deselect, new ChipTool { Clicked = () => Pick.Current.Deselect() }),
		new(ToolbarChipKind.JustMyXaml, new ChipTool { Clicked = () => OverlayState.Current.JustMyXaml = !OverlayState.Current.JustMyXaml }),
	];

	public override void Attach(TapOverlay overlay)
	{
		Pick.Current.Attach(overlay);
		PointerModes.Attach(overlay);
	}

	public override void Detach(TapOverlay overlay)
	{
		PointerModes.Detach(overlay);
		Pick.Current.Detach(overlay);
	}

	public override void Press(TapOverlay overlay, PointerHit hit, MouseButton button)
	{
		if (hit.Element is { } element) Pick.Current.TakeAt(overlay, element, hit.Pointer.Screen, PointerModes.IncludeAll);

		PointerModes.FinishPress(overlay);
	}

	private static void OnOverlay(Action<TapOverlay> work)
	{
		if (TapOverlay.Current is { } overlay) work(overlay);
	}
}

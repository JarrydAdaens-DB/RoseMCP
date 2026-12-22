using System.Windows;
using System.Windows.Input;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>What is under the pointer, as a pointer mode is told about it.</summary>
/// <param name="Pointer">Where the pointer is.</param>
/// <param name="Element">The topmost element there the marks layer can place, or null where there is none.</param>
/// <param name="Bounds">That element's rectangle on the marks layer, or empty.</param>
internal readonly record struct PointerHit(OverlayPointer Pointer, UIElement? Element, Rect Bounds);

/// <summary>
/// A countdown that arms Select later: the Delay tool. Registered on <see cref="PointerModes.Countdown"/> by
/// whichever tool runs one, so arming a mode, going idle, selecting by handle and deselecting can cancel it
/// without knowing who owns it.
/// </summary>
internal interface ISelectCountdown
{
	/// <summary>Whether a countdown is running.</summary>
	bool IsRunning { get; }

	/// <summary>Stops a running countdown without arming anything. Does nothing when none runs.</summary>
	void Cancel();

	/// <summary>Starts the countdown for the delay in <see cref="OverlayState.DelaySeconds"/>; it arms Select through <see cref="PointerModes.Arm"/> when it runs out.</summary>
	void Begin();
}

/// <summary>
/// A tool that is one of the pointer modes: Select, and Rulers. Found with every other
/// <see cref="OverlayTool"/>; deriving from this is what makes it a mode, adds its <see cref="WireName"/> to the
/// <c>select</c> capability, and lets <see cref="PointerModes"/> hand it the pointer while it is armed.
/// <para>
/// Every mode shares one armed capture and the hover mark, as the in-box tap's modes share one capture layer:
/// <see cref="PointerModes"/> resolves each move to a <see cref="PointerHit"/>, draws the hover mark on
/// <see cref="Pick"/>, then calls <see cref="Hover"/>; each press goes to <see cref="Press"/>. A mode does what
/// is particular to it there and nothing about arming.
/// </para>
/// </summary>
internal abstract class PointerModeTool : OverlayTool
{
	/// <summary>The mode this tool is.</summary>
	public abstract PointerMode Mode { get; }

	/// <summary>The item this mode adds to the <c>select</c> capability: <c>pick</c>, <c>rulers</c>.</summary>
	public abstract string WireName { get; }

	/// <summary>The mode was switched on, from idle or from another mode.</summary>
	public virtual void Entered(TapOverlay overlay)
	{
	}

	/// <summary>The mode was switched off: to idle, or to another mode.</summary>
	public virtual void Left(TapOverlay overlay)
	{
	}

	/// <summary>The pointer moved over the app while this mode is armed. The hover mark is already drawn.</summary>
	public virtual void Hover(TapOverlay overlay, PointerHit hit)
	{
	}

	/// <summary>The pointer left the app for somewhere that is not the toolbar while this mode is armed. The hover mark is already gone.</summary>
	public virtual void PointerLeft(TapOverlay overlay)
	{
	}

	/// <summary>A button went down over the app while this mode is armed. The press never reaches the app.</summary>
	public abstract void Press(TapOverlay overlay, PointerHit hit, MouseButton button);
}

/// <summary>
/// The pointer modes: which one is armed, arming and switching between them over one capture, going idle, and
/// the Select chip's rule -- the in-box tap's <c>Point</c>, <c>GoIdle</c>, <c>ToggleMode</c> and
/// <c>SelectChip</c>. The mode itself lives in <see cref="OverlayState.Mode"/>, so the chips light from it.
/// <para>
/// Arming takes the app's pointer through the overlay's <see cref="InputFilter"/>; idle gives it back. Switching
/// between modes keeps the capture that is already up, clearing the hover. Going idle leaves the pick, which is
/// not a mode: clearing it is Deselect's job. UI thread only, the overlay's.
/// </para>
/// </summary>
internal static class PointerModes
{
	private static readonly ModeCapture Capture = new();
	private static TapOverlay? _attached;

	/// <summary>Every mode tool, in the order tools are found.</summary>
	public static IEnumerable<PointerModeTool> Tools => OverlayTools.All.OfType<PointerModeTool>();

	/// <summary>The items the <c>select</c> capability names: one per mode tool.</summary>
	public static IEnumerable<string> WireNames => Tools.Select(tool => tool.WireName).Distinct(StringComparer.Ordinal);

	/// <summary>
	/// Whether the hit test counts every visible element rather than only what WPF would route input to. Set by
	/// whoever last armed from the pipe, and kept by the chip, as the in-box tap keeps it.
	/// </summary>
	public static bool IncludeAll { get; private set; }

	/// <summary>The countdown that arms Select later, where a tool runs one.</summary>
	public static ISelectCountdown? Countdown { get; set; }

	/// <summary>Raised after the mode changes, with the mode before and after.</summary>
	public static event Action<PointerMode, PointerMode>? ModeChanged;

	/// <summary>The tool for <paramref name="mode"/>, or null where none is found.</summary>
	public static PointerModeTool? ToolFor(PointerMode mode) => Tools.FirstOrDefault(tool => tool.Mode == mode);

	/// <summary>
	/// Arms <paramref name="mode"/> over <paramref name="overlay"/>, or switches to it from the mode that is up,
	/// cancelling a countdown: arming is a decision about the pointer now. False where no tool is that mode.
	/// The mode is set before this returns, so a reply written after it reports it.
	/// </summary>
	public static bool Arm(TapOverlay overlay, PointerMode mode, bool includeAll)
	{
		if (ToolFor(mode) is not { } tool) return false;

		Countdown?.Cancel();
		IncludeAll = includeAll;

		var state = overlay.State;
		var before = state.Mode;
		if (before != PointerMode.Idle && before != mode) ToolFor(before)?.Left(overlay);

		Capture.Draining = false;
		overlay.Input.Arm(Capture);
		Pick.Current.Hover(null);
		state.Mode = mode;
		if (before != mode) tool.Entered(overlay);

		Raise(before, mode);
		TapLog.Write($"{state.ModeName} mode armed{(includeAll ? ", every element counting" : string.Empty)}.");
		return true;
	}

	/// <summary>
	/// Leaves whichever mode is on: the pointer goes back to the app, the hover mark goes, a countdown is
	/// cancelled. The pick stays.
	/// </summary>
	public static void GoIdle(TapOverlay? overlay)
	{
		Countdown?.Cancel();
		if (overlay is null)
		{
			OverlayState.Current.Mode = PointerMode.Idle;
			return;
		}

		Capture.Draining = false;
		overlay.Input.Disarm(Capture);
		Leave(overlay);
	}

	/// <summary>
	/// Goes idle at the end of a press, as a pick ends Select: the mode is idle at once, but the capture holds
	/// on until the button comes up, so the app is never handed the release of a press it did not see.
	/// </summary>
	public static void FinishPress(TapOverlay overlay)
	{
		Countdown?.Cancel();
		if (overlay.Input.Capture == Capture)
		{
			Capture.Draining = true;
			overlay.Marks.Wash.Visibility = Visibility.Collapsed;
		}

		Leave(overlay);
	}

	/// <summary>Arms <paramref name="mode"/>, or goes idle when it is the one already armed: a second press of a mode's chip.</summary>
	public static void Toggle(TapOverlay overlay, PointerMode mode)
	{
		if (overlay.State.Mode == mode) GoIdle(overlay);
		else Arm(overlay, mode, IncludeAll);
	}

	/// <summary>
	/// The Select chip: stops a running countdown and nothing else; with no delay set, or Select already on,
	/// toggles Select; otherwise goes idle and starts the countdown, which arms Select when it runs out.
	/// </summary>
	public static void SelectChip(TapOverlay overlay)
	{
		if (Countdown is { IsRunning: true } running)
		{
			running.Cancel();
			return;
		}

		var toggles = overlay.State.DelaySeconds <= 0 || overlay.State.Mode == PointerMode.Select || Countdown is null;
		if (toggles)
		{
			Toggle(overlay, PointerMode.Select);
			return;
		}

		GoIdle(overlay);
		Countdown!.Begin();
	}

	/// <summary>Starts handing the overlay's pointer to the modes. Called as the overlay goes up.</summary>
	public static void Attach(TapOverlay overlay)
	{
		_attached = overlay;
		overlay.Input.PointerLeft += PointerLeft;
	}

	/// <summary>Stops, and goes idle: with the overlay gone there is nothing capturing the pointer.</summary>
	public static void Detach(TapOverlay overlay)
	{
		if (!ReferenceEquals(_attached, overlay)) return;

		overlay.Input.PointerLeft -= PointerLeft;
		GoIdle(overlay);
		_attached = null;
	}

	private static void Leave(TapOverlay overlay)
	{
		var state = overlay.State;
		var before = state.Mode;
		Pick.Current.Hover(null);
		state.Mode = PointerMode.Idle;
		if (before != PointerMode.Idle) ToolFor(before)?.Left(overlay);

		Raise(before, PointerMode.Idle);
	}

	private static void Raise(PointerMode before, PointerMode after)
	{
		if (before == after) return;

		Guard.Run("mode listeners", () => ModeChanged?.Invoke(before, after));
	}

	private static void PointerLeft()
	{
		if (_attached is not { } overlay || overlay.State.Mode == PointerMode.Idle) return;

		Pick.Current.Hover(null);
		ToolFor(overlay.State.Mode)?.PointerLeft(overlay);
	}

	/// <summary>The one capture every mode shares, handing each move and press to the armed mode's tool.</summary>
	private sealed class ModeCapture : IPointerCapture
	{
		/// <summary>Whether the mode has gone idle and this only waits out the press that ended it.</summary>
		public bool Draining { get; set; }

		public void Moved(OverlayPointer pointer)
		{
			if (_attached is not { } overlay) return;

			if (Draining)
			{
				var released = Mouse.LeftButton == MouseButtonState.Released && Mouse.RightButton == MouseButtonState.Released
					&& Mouse.MiddleButton == MouseButtonState.Released;
				if (released) Finish(overlay);
				return;
			}

			if (ToolFor(overlay.State.Mode) is not { } tool) return;

			var hit = Resolve(overlay, pointer);
			Pick.Current.Hover(hit.Element);
			tool.Hover(overlay, hit);
		}

		public void Pressed(OverlayPointer pointer, MouseButton button)
		{
			if (_attached is not { } overlay || Draining) return;
			if (ToolFor(overlay.State.Mode) is not { } tool) return;

			tool.Press(overlay, Resolve(overlay, pointer), button);
		}

		public void Released(OverlayPointer pointer, MouseButton button)
		{
			if (_attached is { } overlay && Draining) Finish(overlay);
		}

		private void Finish(TapOverlay overlay)
		{
			Draining = false;
			overlay.Input.Disarm(this);
		}

		private static PointerHit Resolve(TapOverlay overlay, OverlayPointer pointer)
		{
			var element = TapHitTest.Beneath(overlay, pointer.Screen, IncludeAll, out var bounds);
			return new PointerHit(pointer, element, bounds);
		}
	}
}

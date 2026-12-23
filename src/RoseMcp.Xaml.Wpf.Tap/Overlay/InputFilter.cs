using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>Where the pointer is, as the overlay sees it.</summary>
/// <param name="Screen">On the screen, in device pixels: what a hit test across the app's windows and popups starts from.</param>
/// <param name="Dips">On the marks layer, in the target's client DIPs, or null while the layer is not on screen.</param>
/// <param name="OverToolbar">Whether it is over the toolbar's own window, which no tool treats as the app.</param>
internal readonly record struct OverlayPointer(Point Screen, Point? Dips, bool OverToolbar);

/// <summary>
/// A tool that has armed the <see cref="InputFilter"/> and so receives the pointer instead of the app: Select
/// and Rulers. Called on the overlay's UI thread, before the app would have seen the input.
/// </summary>
internal interface IPointerCapture
{
	/// <summary>The pointer moved over the app.</summary>
	void Moved(OverlayPointer pointer);

	/// <summary>A button went down over the app: any button, and a pen or a touch as the left one.</summary>
	void Pressed(OverlayPointer pointer, MouseButton button);

	/// <summary>A button came up over the app.</summary>
	void Released(OverlayPointer pointer, MouseButton button);
}

/// <summary>
/// The overlay's view of the pointer, from WPF's own input pipeline on the target's dispatcher
/// (<see cref="InputManager.PreProcessInput"/>), which sees input routed to every window on that thread --
/// the app's popups and menus included -- before any of them does. No Win32 hook, and nothing taken while
/// nothing is armed: an unarmed filter only watches.
/// <para>
/// Passively, it reports every pointer move, whether or not the app handles it, through
/// <see cref="PointerMoved"/>, and the pointer leaving the app through <see cref="PointerLeft"/>. That drives
/// the panel's fade, the lens and the pick's own fade, and consumes nothing.
/// </para>
/// <para>
/// Armed by one <see cref="IPointerCapture"/>, it also cancels every press, release, move and wheel over the
/// app, pen and touch included, and hands the presses and moves to the capture instead, so a click picks an
/// element rather than operating it and an open menu stays open under the click. Only over the covered window and
/// its popups: another window of the app, a dialog above all, keeps its input, because nothing in it can be picked and
/// a dialog that ignores the mouse looks like a hung app. Input over the toolbar is never taken, so the chip that
/// armed a mode can disarm it; keyboard input is never taken at all.
/// </para>
/// </summary>
internal sealed class InputFilter
{
	private readonly TapOverlay _overlay;
	private readonly InputManager _manager;
	private readonly MouseEventHandler _leave;
	private readonly UIElement? _targetRoot;
	private readonly HashSet<MouseButton> _held = [];
	private IPointerCapture? _capture;
	private bool _closed;

	/// <summary>Starts watching the input of the calling thread, which must be the target's UI thread.</summary>
	public InputFilter(TapOverlay overlay, UIElement? targetRoot)
	{
		_overlay = overlay;
		_manager = InputManager.Current;
		_manager.PreProcessInput += OnPreProcessInput;

		_leave = (_, _) => Guard.Run("pointer leaving the app", OnTargetLeft);
		_targetRoot = targetRoot;
		_targetRoot?.AddHandler(Mouse.MouseLeaveEvent, _leave, handledEventsToo: true);
	}

	/// <summary>Every pointer move over the app's windows or the toolbar, whoever handles it. Nothing is consumed.</summary>
	public event Action<OverlayPointer>? PointerMoved;

	/// <summary>The pointer left the target for somewhere that is not the toolbar.</summary>
	public event Action? PointerLeft;

	/// <summary>Whether a pen or finger the capture was handed is still down. The mouse's buttons do not say: a cancelled touch never becomes one.</summary>
	public bool ContactDown { get; private set; }

	/// <summary>The capture that has the pointer, if any.</summary>
	public IPointerCapture? Capture => _capture;

	/// <summary>
	/// Gives the pointer to <paramref name="capture"/>, in place of whichever capture had it, and shows the armed
	/// wash over the app unless <paramref name="wash"/> is false.
	/// </summary>
	public void Arm(IPointerCapture capture, bool wash = true)
	{
		if (_closed) return;

		// A button already down was pressed in the app, which must hear it come up or the control under it stays
		// pressed and keeps the mouse.
		if (_capture is null) _held.UnionWith(DownNow());

		_capture = capture;
		_overlay.Marks.Wash.Visibility = wash ? Visibility.Visible : Visibility.Collapsed;
	}

	/// <summary>
	/// Gives the pointer back to the app and hides the wash. With <paramref name="capture"/>, only when that is
	/// the capture holding it, so a tool cannot disarm another's mode by accident.
	/// </summary>
	public void Disarm(IPointerCapture? capture = null)
	{
		if (capture is not null && !ReferenceEquals(capture, _capture)) return;

		_capture = null;
		_overlay.Marks.Wash.Visibility = Visibility.Collapsed;
	}

	/// <summary>Stops watching. Called as the overlay goes, on the same thread it was made on.</summary>
	public void Close()
	{
		if (_closed) return;

		_closed = true;
		_capture = null;
		_manager.PreProcessInput -= OnPreProcessInput;
		_targetRoot?.RemoveHandler(Mouse.MouseLeaveEvent, _leave);
	}

	/// <summary>Where the pointer is now, from the screen, which is the one coordinate space every window of the app shares.</summary>
	public OverlayPointer Locate(PresentationSource? source) => At(Win32.Cursor() ?? default, source);

	private OverlayPointer At(Point screen, PresentationSource? source)
	{
		var overToolbar = TapSurfaces.Owns(source) || TapSurfaces.Owns(HwndSource.FromHwnd(Win32.WindowAt(screen)));
		return new OverlayPointer(screen, _overlay.Marks.FromScreen(screen), overToolbar);
	}

	private void OnPreProcessInput(object sender, PreProcessInputEventArgs e) => Guard.Run("input filter", () => Filter(e));

	private void Filter(PreProcessInputEventArgs e)
	{
		var input = e.StagingItem.Input;
		var routed = input.RoutedEvent;

		if (input is MouseEventArgs mouse)
		{
			var isMove = routed == Mouse.PreviewMouseMoveEvent;
			var isDown = routed == Mouse.PreviewMouseDownEvent;
			var isUp = routed == Mouse.PreviewMouseUpEvent;
			var isWheel = routed == Mouse.PreviewMouseWheelEvent;
			if (!isMove && !isDown && !isUp && !isWheel) return;

			var source = mouse.MouseDevice.ActiveSource;
			var pointer = Locate(source);
			if (isMove) PointerMoved?.Invoke(pointer);

			if (_capture is not { } capture || pointer.OverToolbar) return;
			if (IsElsewhere(source))
			{
				if (isMove) PointerLeft?.Invoke();
				return;
			}

			if (_held.Count > 0)
			{
				// The button this names is coming up, whatever its state reads while the event is in flight.
				var ends = isUp && _held.Remove(((MouseButtonEventArgs)mouse).ChangedButton);
				if (!ends) _held.IntersectWith(DownNow());
				if (ends || _held.Count > 0) return;
			}

			// Cancelling the preview event stops the bubbling one too: WPF raises it only after the preview completes.
			e.Cancel();
			if (isMove) capture.Moved(pointer);
			if (isDown) capture.Pressed(pointer, ((MouseButtonEventArgs)mouse).ChangedButton);
			if (isUp) capture.Released(pointer, ((MouseButtonEventArgs)mouse).ChangedButton);
			return;
		}

		var isPen = input is StylusEventArgs;
		var isTouch = input is TouchEventArgs;
		if (!isPen && !isTouch) return;

		// Before any way out, so a finger lifted over the toolbar cannot leave a pick waiting for it for good.
		if (routed == Stylus.PreviewStylusUpEvent) ContactDown = false;
		if (_capture is not { } armed) return;

		// Where the pen or finger is, not the mouse's cursor, which stays behind while the event is cancelled.
		var from = (input as StylusEventArgs)?.StylusDevice?.ActiveSource ?? (input as TouchEventArgs)?.TouchDevice?.ActiveSource;
		var at = input is StylusEventArgs stylus && from?.RootVisual is UIElement root
			? At(root.PointToScreen(stylus.GetPosition(root)), from)
			: Locate(from);
		if (at.OverToolbar || IsElsewhere(from)) return;

		// A cancelled pen or touch event is never promoted to the mouse, so the capture hears it here, as the left button.
		e.Cancel();
		if (routed == Stylus.PreviewStylusDownEvent)
		{
			ContactDown = true;
			armed.Pressed(at, MouseButton.Left);
		}

		if (routed == Stylus.PreviewStylusUpEvent)
		{
			armed.Released(at, MouseButton.Left);
		}

		if (routed == Stylus.PreviewStylusMoveEvent) armed.Moved(at);
	}

	// Input for another window of the app. Input with no window yet is treated as the target's.
	private bool IsElsewhere(PresentationSource? source) => source is HwndSource { IsDisposed: false } window && !TapHitTest.Covers(_overlay, window);

	/// <summary>The mouse buttons that are down.</summary>
	public static IEnumerable<MouseButton> DownNow()
	{
		if (Mouse.LeftButton == MouseButtonState.Pressed) yield return MouseButton.Left;
		if (Mouse.RightButton == MouseButtonState.Pressed) yield return MouseButton.Right;
		if (Mouse.MiddleButton == MouseButtonState.Pressed) yield return MouseButton.Middle;
		if (Mouse.XButton1 == MouseButtonState.Pressed) yield return MouseButton.XButton1;
		if (Mouse.XButton2 == MouseButtonState.Pressed) yield return MouseButton.XButton2;
	}

	private void OnTargetLeft()
	{
		var pointer = Locate(null);
		if (pointer.OverToolbar) return;

		PointerLeft?.Invoke();
	}
}

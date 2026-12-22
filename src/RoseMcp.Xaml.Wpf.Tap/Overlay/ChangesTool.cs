using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The change marks: an outline round each element a live edit changed, and a tag under it saying what changed,
/// to what, and how long ago -- the native taps' <c>tap_tool_changes.h</c>, drawn on the marks layer. Owns the
/// Changes chip, which switches them, as <c>changes on|off</c> does from a window.
/// <para>
/// What to draw comes from <see cref="TapChanges"/>, which the apply command fills in the dispatch that made the
/// changes and a session's end empties. Each mark is placed by looking its element up by handle every time rather
/// than holding it, so a mark never keeps an element the app let go alive, and one whose element is gone, in
/// another window or without a size is simply not drawn that time.
/// </para>
/// <para>
/// Placed again once a second while any mark is inside its ten minutes, as the native tap places them, and also
/// as the app lays itself out and as its window moves, so a mark follows an element that moved without waiting for
/// the next tick. The timer and the layout listener run only while there is a mark to place.
/// </para>
/// <para>
/// Teal rather than the accent, because the accent is the pick's: an element both picked and changed has to show
/// both, and two crimson outlines one inside the other read as one thicker one.
/// </para>
/// </summary>
internal sealed class ChangesTool : OverlayTool
{
	// How far the outline sits outside its element, so it does not cover the edge the change may have been about.
	private const double Outset = 3.0;

	// The tag's height, as every badge on the overlay is, for keeping it inside the window.
	private const double BadgeHeight = 18.0;

	// A tag's longest value, beyond which it is cut: a long string would make a tag wider than its element.
	private const int MaxValueLength = 24;

	private static readonly SolidColorBrush Line = OverlayLook.Brush(0xFF, 0x0E, 0x9F, 0xBF);
	private static readonly SolidColorBrush Contrast = OverlayLook.Brush(0xB0, 0x10, 0x10, 0x14);
	private static readonly SolidColorBrush TagBackground = OverlayLook.Brush(0xF0, 0x0E, 0x7C, 0x96);
	private static readonly SolidColorBrush TagBorder = OverlayLook.Brush(0x90, 0x10, 0x10, 0x14);

	private readonly Dictionary<ulong, Drawn> _drawn = [];
	private readonly Action _recorded;
	private readonly Action _stateChanged;
	private readonly Action _moved;
	private readonly EventHandler _laidOut;
	private TapOverlay? _overlay;
	private DispatcherTimer? _timer;
	private UIElement? _layoutRoot;
	private bool _shown;
	private bool _placePending;

	public ChangesTool()
	{
		_recorded = () => Later("change marks", Draw);
		_stateChanged = () => Guard.Run("change marks switch", OnStateChanged);
		_moved = () => Guard.Run("change marks", Draw);
		_laidOut = (_, _) => PlaceSoon();
	}

	public override IEnumerable<KeyValuePair<ToolbarChipKind, ChipTool>> Chips =>
	[
		new(ToolbarChipKind.Changes, new ChipTool
		{
			Clicked = () => OverlayState.Current.ChangesShown = !OverlayState.Current.ChangesShown,
		}),
	];

	public override void Attach(TapOverlay overlay)
	{
		_overlay = overlay;
		_shown = overlay.State.ChangesShown;
		_timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Guard.Run("change marks", Draw), overlay.Dispatcher);
		_timer.Stop();

		TapChanges.Changed += _recorded;
		overlay.State.Changed += _stateChanged;
		overlay.Moved += _moved;

		Draw();
	}

	public override void Detach(TapOverlay overlay)
	{
		TapChanges.Changed -= _recorded;
		overlay.State.Changed -= _stateChanged;
		overlay.Moved -= _moved;
		StopFollowing();

		foreach (var drawn in _drawn.Values)
		{
			overlay.Marks.Marks.Children.Remove(drawn.Box);
			overlay.Marks.Marks.Children.Remove(drawn.Tag);
		}

		_drawn.Clear();
		_timer = null;
		_overlay = null;
	}

	// On: every change this session made is drawn again, each for another ten minutes from the press. Off: every
	// mark comes down and the timer stops. Any other state change leaves the marks alone.
	private void OnStateChanged()
	{
		if (_overlay is null) return;

		var shown = _overlay.State.ChangesShown;
		if (shown == _shown) return;

		_shown = shown;
		TapLog.Write($"overlay: change marks {(shown ? "on" : "off")}");

		// Restart raises TapChanges.Changed, which draws.
		if (shown) TapChanges.Restart();
		else Draw();
	}

	// Places every mark still inside its ten minutes, takes down the rest and any whose change was forgotten, and
	// keeps the timer and the layout listener running only while a mark is inside its time.
	private void Draw()
	{
		if (_overlay is not { } overlay) return;

		var marks = TapChanges.Snapshot();
		var now = Environment.TickCount64;
		var wall = DateTime.Now;
		var any = false;

		foreach (var gone in _drawn.Keys.Where(handle => marks.All(mark => mark.Handle != handle)).ToList())
		{
			overlay.Marks.Marks.Children.Remove(_drawn[gone].Box);
			overlay.Marks.Marks.Children.Remove(_drawn[gone].Tag);
			_drawn.Remove(gone);
		}

		foreach (var mark in marks)
		{
			var inTime = now - mark.Since <= TapChanges.Lifetime.TotalMilliseconds;
			if (!_shown || !inTime)
			{
				if (_drawn.TryGetValue(mark.Handle, out var stale)) Conceal(stale);
				continue;
			}

			// Counted whether or not it can be drawn now: an element scrolled away or collapsed for a moment is
			// drawn again when it comes back, inside the same ten minutes.
			any = true;
			if (!Place(overlay, mark, wall) && _drawn.TryGetValue(mark.Handle, out var hidden)) Conceal(hidden);
		}

		if (any) StartFollowing(overlay);
		else StopFollowing();
	}

	private bool Place(TapOverlay overlay, TapChangeMark mark, DateTime wall)
	{
		if (TapHandles.Resolve(mark.Handle) is not UIElement element) return false;
		if (!element.Dispatcher.CheckAccess()) return false;
		if (!overlay.Marks.TryGetBounds(element, overlay.TargetHandle, out var rect)) return false;

		if (!_drawn.TryGetValue(mark.Handle, out var drawn)) _drawn[mark.Handle] = drawn = Build(overlay);

		// Each value set only when it differs, so placing marks that have not moved causes no layout of its own,
		// and the layout listener that called this has nothing to answer.
		SetIfChanged(drawn.Box, FrameworkElement.WidthProperty, rect.Width + (2.0 * Outset));
		SetIfChanged(drawn.Box, FrameworkElement.HeightProperty, rect.Height + (2.0 * Outset));
		SetIfChanged(drawn.Box, Canvas.LeftProperty, rect.X - Outset);
		SetIfChanged(drawn.Box, Canvas.TopProperty, rect.Y - Outset);
		drawn.Box.Visibility = Visibility.Visible;

		var words = Words(mark, wall);
		if (drawn.Text.Text != words) drawn.Text.Text = words;

		// Under the element's lower left, where the pick's caption -- above, at the upper left -- is not; inside the
		// element instead where under it would be off the bottom of the window.
		var below = rect.Bottom + Outset + 2.0;
		var top = below + BadgeHeight > overlay.Extent.Height ? rect.Bottom - BadgeHeight - 2.0 : below;
		SetIfChanged(drawn.Tag, Canvas.LeftProperty, rect.X);
		SetIfChanged(drawn.Tag, Canvas.TopProperty, top);
		drawn.Tag.Visibility = Visibility.Visible;
		return true;
	}

	private static Drawn Build(TapOverlay overlay)
	{
		var box = OverlayWidgets.Plain(new Grid { IsHitTestVisible = false, Visibility = Visibility.Collapsed });

		// The dark companion, for the reason every outline here has one: one stroke in one colour disappears on an
		// app drawn in it.
		box.Children.Add(OverlayWidgets.Plain(new Rectangle
		{
			Stroke = Contrast,
			StrokeThickness = 1,
			Margin = new Thickness(-1.5),
			StrokeDashArray = [3, 2],
			IsHitTestVisible = false,
		}));
		box.Children.Add(OverlayWidgets.Plain(new Rectangle
		{
			Stroke = Line,
			StrokeThickness = 1.5,
			StrokeDashArray = [3, 2],
			IsHitTestVisible = false,
		}));

		var text = OverlayWidgets.Label(string.Empty, 11.0, 0xFF);
		text.IsHitTestVisible = false;

		var tag = OverlayWidgets.Plain(new Border
		{
			IsHitTestVisible = false,
			Visibility = Visibility.Collapsed,
			Background = TagBackground,
			BorderBrush = TagBorder,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			Padding = new Thickness(5, 1, 5, 2),
			Child = text,
		});

		overlay.Marks.Marks.Children.Add(box);
		overlay.Marks.Marks.Children.Add(tag);
		return new Drawn(box, tag, text);
	}

	private static void Conceal(Drawn drawn)
	{
		drawn.Box.Visibility = Visibility.Collapsed;
		drawn.Tag.Visibility = Visibility.Collapsed;
	}

	/// <summary>
	/// "Margin 12,0,12,0 → 8,0,8,0 · agent · 2 min ago", with how many other properties changed when more than one
	/// did. The newest change leads because it is the one an agent has just said it made.
	/// </summary>
	internal static string Words(TapChangeMark mark, DateTime wall)
	{
		if (mark.Changes.Count == 0) return string.Empty;

		var newest = mark.Changes[^1];
		var now = newest.New.Length == 0 ? "cleared" : Shortened(newest.New);
		var words = $"{newest.Property} {Shortened(newest.Old)} \u2192 {now}";

		var others = mark.Changes.Select(change => change.Property).Where(property => property != newest.Property).Distinct(StringComparer.Ordinal).Count();
		if (others > 0) words += $" +{others} more";

		return $"{words} \u00B7 agent \u00B7 {Ago(wall - newest.When)}";
	}

	// An empty value is said as two quotes rather than as nothing: a TextBlock's text really can be empty, and
	// "Text  → Hello" reads as a value that went missing.
	private static string Shortened(string value)
	{
		if (value.Length == 0) return "\"\"";
		if (value.Length <= MaxValueLength) return value;

		return value[..(MaxValueLength - 1)] + "\u2026";
	}

	private static string Ago(TimeSpan elapsed)
	{
		var minutes = (long)elapsed.TotalMinutes;
		if (minutes < 1) return "just now";
		if (minutes == 1) return "1 min ago";

		return $"{minutes} min ago";
	}

	private static void SetIfChanged(DependencyObject target, DependencyProperty property, double value)
	{
		var current = (double)target.GetValue(property);
		var same = current == value || (double.IsNaN(current) && double.IsNaN(value));
		if (!same) target.SetValue(property, value);
	}

	private void StartFollowing(TapOverlay overlay)
	{
		if (_timer is { IsEnabled: false }) _timer.Start();
		if (_layoutRoot is not null) return;

		_layoutRoot = overlay.Target.RootVisual as UIElement;
		if (_layoutRoot is not null) _layoutRoot.LayoutUpdated += _laidOut;
	}

	private void StopFollowing()
	{
		_timer?.Stop();
		if (_layoutRoot is null) return;

		_layoutRoot.LayoutUpdated -= _laidOut;
		_layoutRoot = null;
	}

	// LayoutUpdated comes for every layout pass on the thread, the marks layer's own included, so one placing is
	// queued behind the pass that asked rather than one per pass; and placing what has not moved sets nothing, so a
	// pass the placing caused asks for nothing more.
	private void PlaceSoon()
	{
		if (_placePending || _overlay is not { } overlay) return;

		_placePending = true;
		overlay.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
		{
			_placePending = false;
			Guard.Run("change marks", Draw);
		});
	}

	// TapChanges.Changed is raised on whichever thread changed it: the apply's UI thread, which is usually the
	// overlay's and is drawn on at once, or a pool thread at a session's end, which queues the drawing.
	private void Later(string what, Action work)
	{
		if (_overlay is not { } overlay) return;

		if (overlay.Dispatcher.CheckAccess())
		{
			Guard.Run(what, work);
			return;
		}

		UiThread.Post(overlay.Dispatcher, () => Guard.Run(what, work));
	}

	private sealed record Drawn(Grid Box, Border Tag, TextBlock Text);
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// Rulers: the pointer mode that measures from the pick -- the in-box tap's <c>RoseRulersTool</c> and its part of
/// <c>OnPick</c>. It draws the anchor's box model as bands, the distances from the anchor to whatever the pointer
/// is over as dimension lines with their numbers, and fills a row under the toolbar with the anchor's size, margin
/// and padding; a click pins a measurement so it holds still to be read or asked about.
/// <para>
/// It reads the pick and writes it only the way a click in Select would: the anchor is <see cref="Pick.Current"/>,
/// and with nothing picked the first click picks it. With an anchor, a click on nothing is ignored, on the anchor
/// lets a pin go, on the pinned element re-anchors there, and on anything else pins the measurement to it -- the
/// first click pins, because a measurement that follows the pointer is gone by the time the pointer reaches the
/// toolbar to send it. Picking does not end this mode, as it ends Select: a sweep from one element to its
/// neighbours is the whole gesture.
/// </para>
/// <para>
/// Everything is drawn on the marks layer, built once per overlay and re-aimed: bands under the pick's outlines,
/// because a translucent fill over the outline would wash out the one line that says where the element ends;
/// dimension lines over them, because the number is what is being read. The geometry is
/// <see cref="RulerGeometry"/>. The pin outlives nothing but the mode and the anchor: leaving the mode, a new pick,
/// or the pinned element losing its bounds lets it go. UI thread only, the overlay's.
/// </para>
/// </summary>
internal sealed class RulersTool : PointerModeTool
{
	// The fallback size of a label that measured as nothing, as the in-box tap takes it.
	private const double FallbackLabelWidth = 28.0;

	// Above and below the pick's marks, which sit at the canvas's default z-index.
	private const int BandLayer = -1;
	private const int LeaderLayer = 1;

	// How far a tick reaches either side of its line.
	private const double CapReach = 4.0;

	// The room a label is measured in: any number larger than the window does.
	private const double LabelRoom = 4096.0;

	private readonly Action _pickChanged;
	private readonly EventHandler _pinnedLaidOut;
	private readonly List<RulerRect> _placedLabels = [];
	private readonly List<Leader> _leaders = [];
	private readonly List<Rectangle> _strips = [];
	private TapOverlay? _overlay;
	private Band? _marginBand;
	private Band? _borderBand;
	private Band? _paddingBand;
	private Border? _row;
	private Readout? _size;
	private Readout? _margin;
	private Readout? _padding;
	private Readout? _pin;
	private UIElement? _pinnedElement;
	private Rect _pinnedRect;
	private ulong _pinnedAnchor;

	/// <summary>Made once, on the endpoint's thread, when the tools are found; touches nothing of WPF's.</summary>
	public RulersTool()
	{
		_pickChanged = () => Refresh(_overlay?.State.Mode == PointerMode.Rulers);
		_pinnedLaidOut = (_, _) => Guard.Run("following a pinned measurement", FollowPinned);
	}

	/// <summary>The one Rulers tool, for a piece that needs the pinned measurement: Ask sends it. Null where it could not be made.</summary>
	public static RulersTool? Current => OverlayTools.All.OfType<RulersTool>().FirstOrDefault();

	public override PointerMode Mode => PointerMode.Rulers;

	public override string WireName => "rulers";

	public override IEnumerable<KeyValuePair<ToolbarChipKind, ChipTool>> Chips =>
	[
		new(ToolbarChipKind.Rulers, new ChipTool
		{
			Clicked = () =>
			{
				if (TapOverlay.Current is { } overlay) PointerModes.Toggle(overlay, PointerMode.Rulers);
			},
		}),
	];

	/// <summary>Whether a measurement is pinned: drawn and held still whatever the pointer is over, until it is let go. What Ask sends as a measurement.</summary>
	public bool Pinned { get; private set; }

	/// <summary>The pinned measurement in words, naming both elements, for an agent to read; empty with no pin.</summary>
	public string PinnedWords { get; private set; } = string.Empty;

	/// <summary>The handle of the element the pinned measurement was taken to; 0 with no pin. Its anchor is the pick.</summary>
	public ulong PinnedHandle { get; private set; }

	public override void Attach(TapOverlay overlay)
	{
		_overlay = overlay;

		_marginBand = BuildBand(overlay, OverlayLook.Brush(0x4C, 0xF9, 0xA8, 0x5C)); // orange, outside the element
		_borderBand = BuildBand(overlay, OverlayLook.Brush(0x4C, 0xF2, 0xD0, 0x7A)); // yellow, the border itself
		_paddingBand = BuildBand(overlay, OverlayLook.Brush(0x4C, 0x9B, 0xC8, 0x7A)); // green, inside it

		for (var leader = 0; leader < 4; leader++) _leaders.Add(BuildLeader(overlay));

		BuildRow(overlay);
		Pick.Current.Changed += _pickChanged;
		Refresh(overlay.State.Mode == PointerMode.Rulers);
	}

	public override void Detach(TapOverlay overlay)
	{
		if (!ReferenceEquals(_overlay, overlay)) return;

		Pick.Current.Changed -= _pickChanged;
		Unpin();

		var marks = overlay.Marks.Marks.Children;
		foreach (var strip in _strips) marks.Remove(strip);
		foreach (var leader in _leaders)
		{
			foreach (var part in leader.Parts) marks.Remove(part);
		}

		_strips.Clear();
		_leaders.Clear();
		_marginBand = _borderBand = _paddingBand = null;
		_row = null;
		_size = _margin = _padding = _pin = null;
		_overlay = null;
	}

	public override void Entered(TapOverlay overlay)
	{
		ClearMeasurement();
		Refresh(armed: true);
	}

	// Called before the mode switches to another, and after it goes idle, so the state is not asked which it is.
	public override void Left(TapOverlay overlay)
	{
		ClearMeasurement();
		Refresh(armed: false);
	}

	public override void Hover(TapOverlay overlay, PointerHit hit) => MeasureTo(hit.Element, hit.Bounds);

	public override void PointerLeft(TapOverlay overlay) => ClearMeasurement();

	public override void Press(TapOverlay overlay, PointerHit hit, MouseButton button)
	{
		var pick = Pick.Current;
		if (pick.Has && PinOrUnpin(hit)) return;

		if (hit.Element is { } element) pick.TakeAt(overlay, element, hit.Pointer.Screen, PointerModes.IncludeAll);

		// The pointer is over the new anchor, so there is nothing to measure to.
		ClearMeasurement();
	}

	// What a click does with an anchor, where it is not a pick: true when it was handled here, false when it
	// moves the anchor as a pick would.
	private bool PinOrUnpin(PointerHit hit)
	{
		if (hit.Element is not { } element) return true;

		if (ReferenceEquals(element, Pick.Current.Element))
		{
			Unpin();
			return true;
		}

		if (Pinned && ReferenceEquals(element, _pinnedElement))
		{
			Unpin();
			return false;
		}

		Pin(element, hit.Bounds);
		return true;
	}

	private void Pin(UIElement element, Rect bounds)
	{
		var pick = Pick.Current;
		if (!pick.Has || pick.Element is null) return;

		Pinned = true;
		_pinnedElement = element;
		PinnedHandle = TapHandles.For(element);
		_pinnedAnchor = pick.Handle;
		element.LayoutUpdated += _pinnedLaidOut;
		DrawPinned(bounds);

		TapLog.Write($"Rulers pinned {PinnedWords}.");
		OverlayState.Current.Refresh();
	}

	private void Unpin()
	{
		if (!Pinned) return;

		Pinned = false;
		if (_pinnedElement is { } pinned) pinned.LayoutUpdated -= _pinnedLaidOut;
		_pinnedElement = null;
		PinnedHandle = 0;
		_pinnedAnchor = 0;
		PinnedWords = string.Empty;
		_pin?.Fill(string.Empty);
		HideLeaders();

		OverlayState.Current.Refresh();
	}

	// The pick follows the anchor; this follows the other end, which can move or go while the anchor stays put. Raised
	// for every layout pass, the ones this drawing causes included, so nothing is done until the rectangle differs.
	private void FollowPinned()
	{
		if (!Pinned || _pinnedElement is not { } pinned || _overlay is null) return;

		if (!pinned.IsVisible || !_overlay.Marks.TryGetBounds(pinned, _overlay.TargetHandle, out var rect)) Unpin();
		else if (rect != _pinnedRect) DrawPinned(rect);
	}

	// Draws the anchor's box model and fills the readout, or takes both away: called wherever the mode, the anchor
	// or the anchor's geometry changes, so one place decides what the mode shows.
	private void Refresh(bool armed)
	{
		if (_row is not null) _row.Visibility = armed ? Visibility.Visible : Visibility.Collapsed;

		// A pin is a measurement from one anchor, so it goes with the mode and with the anchor: held over a
		// different pick it would be a number about two elements nobody is pointing at any more.
		if (!armed || Pick.Current.Handle != _pinnedAnchor) Unpin();

		if (!armed)
		{
			HideBands();
			HideLeaders();
			return;
		}

		var pick = Pick.Current;
		if (_overlay is null || !pick.Has || pick.Element is not { } anchor || !_overlay.Marks.TryGetBounds(anchor, _overlay.TargetHandle, out var rect))
		{
			HideBands();
			SetReadout(string.Empty, string.Empty, string.Empty);
			return;
		}

		// The anchor moved, or the app laid out again: a pinned measurement is taken again rather than left
		// describing where the two elements were, and one whose element has gone is let go.
		if (Pinned)
		{
			if (_pinnedElement is { } pinned && _overlay.Marks.TryGetBounds(pinned, _overlay.TargetHandle, out var pinnedRect)) DrawPinned(pinnedRect);
			else Unpin();
		}

		var margin = anchor is FrameworkElement framework ? Edges(framework.Margin) : default;
		var border = BorderOf(anchor);
		var padding = PaddingOf(anchor);

		var bands = RulerGeometry.BoxModel(ToRuler(rect), margin, border, padding ?? default);
		PlaceBand(_marginBand, bands.Margin, bands.Border);
		PlaceBand(_borderBand, bands.Border, bands.Padding);
		PlaceBand(_paddingBand, bands.Padding, bands.Content);

		// The numbers go in the row rather than on the bands: eight labels round a button is something drawn over
		// the app, not a reading of it, and the row can say what a band cannot -- which sides are zero, and that a
		// type has no padding at all.
		SetReadout(
			RulerGeometry.Number(rect.Width) + "\u00D7" + RulerGeometry.Number(rect.Height),
			"Margin " + RulerGeometry.Thick(margin),
			padding is { } has ? "Padding " + RulerGeometry.Thick(has) : "Padding none");
	}

	// An empty pill is a blank lozenge that says nothing, so a value with nothing to report takes its pill with
	// it. The size pill stays: with nothing anchored it is the one that says what to do about that.
	private void SetReadout(string size, string margin, string padding)
	{
		_size?.Fill(size.Length == 0 ? "click an element to anchor" : size);
		_margin?.Fill(margin);
		_padding?.Fill(padding);
	}

	// Takes the dimension lines away when there is nothing to measure. The bands stay, since they describe the
	// anchor rather than a gap; so does a pin, which is held still precisely so the pointer can go elsewhere.
	private void ClearMeasurement()
	{
		if (!Pinned) HideLeaders();
	}

	// Measures whatever is under the pointer against the anchor. A pin holds the lines, so the pointer moves nothing.
	private void MeasureTo(UIElement? element, Rect bounds)
	{
		if (Pinned) return;

		var pick = Pick.Current;
		var nothingToMeasure = element is null || bounds.IsEmpty || !pick.Has || pick.Element is null || pick.AnchorRect.IsEmpty;
		if (nothingToMeasure || ReferenceEquals(element, pick.Element))
		{
			// The anchor against itself is four zeroes drawn over the bands that already say what they mean.
			HideLeaders();
			return;
		}

		DrawMeasurement(RulerGeometry.Measure(ToRuler(pick.AnchorRect), ToRuler(bounds)));
	}

	// Draws the pinned measurement and says it: in the row as numbers, and for Ask as a sentence.
	private void DrawPinned(Rect bounds)
	{
		_pinnedRect = bounds;
		var pick = Pick.Current;
		var measurement = RulerGeometry.Measure(ToRuler(pick.AnchorRect), ToRuler(bounds));
		DrawMeasurement(measurement);

		var anchor = pick.Element is { } picked ? MarkWidgets.Describe(picked) : "the anchor";
		var other = _pinnedElement is { } pinned ? MarkWidgets.Describe(pinned) : "the other element";
		PinnedWords = RulerGeometry.PinnedWords(anchor, other, measurement);
		_pin?.Fill(RulerGeometry.PinnedPill(other, measurement));
	}

	// One measurement as up to four dimension lines: one per axis where the rectangles miss, and two where they
	// overlap, one in from each of the anchor's edges, so a nested element carries its inset on all four sides.
	private void DrawMeasurement(RulerMeasurement measurement)
	{
		HideLeaders();

		// Collisions are decided within one measurement, and the two captions are seeded first: both sit at a
		// rectangle's top-left corner, exactly where the top and left insets are measured.
		_placedLabels.Clear();
		foreach (var caption in Pick.Current.Captions) Occupy(caption);

		var anchor = measurement.Anchor;
		var hovered = measurement.Hovered;
		var alongY = RulerGeometry.LeaderCross(anchor.Top, anchor.Bottom, hovered.Top, hovered.Bottom);
		var alongX = RulerGeometry.LeaderCross(anchor.Left, anchor.Right, hovered.Left, hovered.Right);

		var next = 0;
		var horizontal = measurement.Horizontal;
		if (horizontal.Separated)
		{
			var from = horizontal.Before ? anchor.Left : anchor.Right;
			var to = horizontal.Before ? hovered.Right : hovered.Left;
			DrawLeader(next++, true, from, to, alongY, horizontal.Gap, anchor, hovered);
		}
		else
		{
			DrawLeader(next++, true, anchor.Left, hovered.Left, alongY, horizontal.Low, anchor, hovered);
			DrawLeader(next++, true, anchor.Right, hovered.Right, alongY, horizontal.High, anchor, hovered);
		}

		var vertical = measurement.Vertical;
		if (vertical.Separated)
		{
			var from = vertical.Before ? anchor.Top : anchor.Bottom;
			var to = vertical.Before ? hovered.Bottom : hovered.Top;
			DrawLeader(next, false, from, to, alongX, vertical.Gap, anchor, hovered);
		}
		else
		{
			DrawLeader(next++, false, anchor.Top, hovered.Top, alongX, vertical.Low, anchor, hovered);
			DrawLeader(next, false, anchor.Bottom, hovered.Bottom, alongX, vertical.High, anchor, hovered);
		}
	}

	// One dimension line, from an edge of the anchor (from) to an edge of the hovered element (to), which is what
	// lets each extension know whose rectangle to reach back to.
	private void DrawLeader(int index, bool horizontal, double from, double to, double cross, double value, RulerRect anchor, RulerRect hovered)
	{
		if (index >= _leaders.Count) return;

		var leader = _leaders[index];
		Stroke(leader.Contrast, horizontal, from, to, cross);
		Stroke(leader.Line, horizontal, from, to, cross);

		// The ticks leave a line of no length still reading as a measurement: flush edges are a gap of zero, a real
		// answer nothing else on screen would show.
		Cap(leader.CapFrom, horizontal, from, cross);
		Cap(leader.CapTo, horizontal, to, cross);

		Extend(leader.ExtendFrom, horizontal, from, cross, anchor);
		Extend(leader.ExtendTo, horizontal, to, cross, hovered);

		Caption(leader, horizontal, from, to, cross, anchor, RulerGeometry.Number(value));
	}

	private void Caption(Leader leader, bool horizontal, double from, double to, double cross, RulerRect anchor, string text)
	{
		var label = leader.Label;
		MarkWidgets.SetCaption(label, text);

		// Measured here rather than read off ActualWidth, which is the last layout pass's answer and nothing for a
		// label shown for the first time. Shown first, because WPF measures a collapsed element as no size at all.
		label.Visibility = Visibility.Visible;
		label.Measure(new Size(LabelRoom, LabelRoom));
		var desired = label.DesiredSize;
		var width = desired.Width > 0.0 ? desired.Width : FallbackLabelWidth;
		var height = desired.Height > 0.0 ? desired.Height : MarkWidgets.BadgeHeight;

		var rect = RulerGeometry.PlaceLabel(width, height, horizontal, from, to, cross, anchor, _placedLabels, out var moved);
		Canvas.SetLeft(label, rect.Left);
		Canvas.SetTop(label, rect.Top);

		// Only for a number moved off its own line; one on the line, or squared up with its end, is already attached.
		if (!moved)
		{
			leader.Tie.Visibility = Visibility.Collapsed;
			return;
		}

		var (x1, y1, x2, y2) = RulerGeometry.Tie(rect, horizontal, from, to, cross);
		SetLine(leader.Tie, x1, y1, x2, y2);
	}

	// Counts a caption already on the canvas as taken. One not shown, or never laid out, claims nothing.
	private void Occupy(Border badge)
	{
		if (badge.Visibility != Visibility.Visible) return;

		var left = Canvas.GetLeft(badge);
		var top = Canvas.GetTop(badge);
		if (double.IsNaN(left) || double.IsNaN(top)) return;
		if (badge.ActualWidth <= 0.0 || badge.ActualHeight <= 0.0) return;

		_placedLabels.Add(new RulerRect(left, top, badge.ActualWidth, badge.ActualHeight));
	}

	private static void Stroke(Line line, bool horizontal, double from, double to, double cross) =>
		SetLine(line, horizontal ? from : cross, horizontal ? cross : from, horizontal ? to : cross, horizontal ? cross : to);

	private static void Cap(Line line, bool horizontal, double at, double cross)
	{
		SetLine(line, horizontal ? at : cross - CapReach, horizontal ? cross - CapReach : at, horizontal ? at : cross + CapReach, horizontal ? cross + CapReach : at);
	}

	// The dashed line back to a rectangle the dimension line does not touch, the way a drawing does it; where the
	// line already crosses the rectangle an extension would lie over the element for no reason.
	private static void Extend(Line line, bool horizontal, double at, double cross, RulerRect rect)
	{
		var low = horizontal ? rect.Top : rect.Left;
		var high = horizontal ? rect.Bottom : rect.Right;
		if (cross >= low && cross <= high)
		{
			line.Visibility = Visibility.Collapsed;
			return;
		}

		var edge = cross < low ? low : high;
		Stroke(line, !horizontal, edge, cross, at);
	}

	private static void SetLine(Line line, double x1, double y1, double x2, double y2)
	{
		line.X1 = x1;
		line.Y1 = y1;
		line.X2 = x2;
		line.Y2 = y2;
		line.Visibility = Visibility.Visible;
	}

	private void HideLeaders()
	{
		foreach (var leader in _leaders)
		{
			foreach (var part in leader.Parts) part.Visibility = Visibility.Collapsed;
		}
	}

	private void HideBands()
	{
		foreach (var strip in _strips) strip.Visibility = Visibility.Collapsed;
	}

	private static void PlaceBand(Band? band, RulerRect outer, RulerRect inner)
	{
		if (band is null) return;

		var frame = RulerGeometry.Frame(outer, inner);
		for (var side = 0; side < band.Strips.Length; side++)
		{
			var strip = band.Strips[side];
			if (frame[side] is not { } rect)
			{
				strip.Visibility = Visibility.Collapsed;
				continue;
			}

			strip.Width = rect.Width;
			strip.Height = rect.Height;
			Canvas.SetLeft(strip, rect.Left);
			Canvas.SetTop(strip, rect.Top);
			strip.Visibility = Visibility.Visible;
		}
	}

	/// <summary>
	/// An element's padding, or null where its type has none. WPF declares <c>Padding</c> on <see cref="Control"/>,
	/// <see cref="Border"/> and <see cref="TextBlock"/> and nowhere common to them, so each is asked in turn. A type
	/// with none is not a type whose padding is nothing: a band of no width would draw the two the same, and the
	/// readout says which.
	/// </summary>
	private static RulerEdges? PaddingOf(UIElement element) => element switch
	{
		Control control => Edges(control.Padding),
		Border border => Edges(border.Padding),
		TextBlock text => Edges(text.Padding),
		_ => null,
	};

	// The border thickness, on the same terms: the element's own rectangle takes it in, so without it the padding
	// band would start at the outside of the border and be wrong by exactly the border.
	private static RulerEdges BorderOf(UIElement element) => element switch
	{
		Control control => Edges(control.BorderThickness),
		Border border => Edges(border.BorderThickness),
		_ => default,
	};

	private static RulerEdges Edges(Thickness thickness) => new(thickness.Left, thickness.Top, thickness.Right, thickness.Bottom);

	private static RulerRect ToRuler(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

	private Band BuildBand(TapOverlay overlay, Brush fill)
	{
		var strips = new Rectangle[4];
		for (var side = 0; side < strips.Length; side++)
		{
			var strip = OverlayWidgets.Plain(new Rectangle { Fill = fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed });
			Panel.SetZIndex(strip, BandLayer);
			overlay.Marks.Marks.Children.Add(strip);
			_strips.Add(strip);
			strips[side] = strip;
		}

		return new Band(strips);
	}

	private static Leader BuildLeader(TapOverlay overlay)
	{
		// The dark companion goes down first and wider, so it shows as a fringe either side of the rose line: a rose
		// line on a rose-coloured app is no line at all.
		var contrast = RulerLine(OverlayLook.Brush(0xB0, 0x10, 0x10, 0x14), 3.0, dashed: false);
		var line = RulerLine(OverlayLook.Accent, 1.0, dashed: false);
		var capFrom = RulerLine(OverlayLook.Accent, 1.0, dashed: false);
		var capTo = RulerLine(OverlayLook.Accent, 1.0, dashed: false);
		var extendFrom = RulerLine(OverlayLook.Brush(0x80, 0xC2, 0x18, 0x5B), 1.0, dashed: true);
		var extendTo = RulerLine(OverlayLook.Brush(0x80, 0xC2, 0x18, 0x5B), 1.0, dashed: true);

		// Added before the label, so it passes behind the number rather than across it.
		var tie = RulerLine(OverlayLook.Brush(0xC0, 0xC2, 0x18, 0x5B), 1.0, dashed: false);
		var label = MarkWidgets.Badge();

		var leader = new Leader(contrast, line, capFrom, capTo, extendFrom, extendTo, tie, label);
		foreach (var part in leader.Parts)
		{
			Panel.SetZIndex(part, LeaderLayer);
			overlay.Marks.Marks.Children.Add(part);
		}

		return leader;
	}

	private static Line RulerLine(Brush stroke, double thickness, bool dashed)
	{
		var line = OverlayWidgets.Plain(new Line { Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false, Visibility = Visibility.Collapsed });
		if (dashed)
		{
			var dashes = new DoubleCollection { 2, 2 };
			dashes.Freeze();
			line.StrokeDashArray = dashes;
		}

		return line;
	}

	// The readout under the first row: hidden until the mode is on, for the reason the zoom row is -- a row that is
	// always there makes every app carry a taller toolbar for a mode almost nobody is in. Four pills, six apart,
	// in a frame padded as the in-box tap pads its row.
	private void BuildRow(TapOverlay overlay)
	{
		_size = new Readout(0xC8, OverlayLook.Idle);
		_margin = new Readout(0xE8, OverlayLook.Idle);
		_padding = new Readout(0xE8, OverlayLook.Idle);
		_pin = new Readout(0xFF, OverlayLook.Brush(0xFF, 0x0E, 0x7C, 0x96));
		_size.Fill("click an element to anchor");
		_margin.Fill(string.Empty);
		_padding.Fill(string.Empty);
		_pin.Fill(string.Empty);

		var pills = OverlayWidgets.Plain(new StackPanel { Orientation = Orientation.Horizontal });
		foreach (var readout in new[] { _size, _margin, _padding, _pin })
		{
			if (pills.Children.Count > 0) readout.Pill.Margin = new Thickness(6, 0, 0, 0);
			pills.Children.Add(readout.Pill);
		}

		_row = OverlayWidgets.Plain(new Border
		{
			Padding = new Thickness(6, 0, 4, 3),
			Visibility = Visibility.Collapsed,
			HorizontalAlignment = HorizontalAlignment.Left,
			Child = pills,
		});
		overlay.Toolbar.AddRow(_row);
	}

	/// <summary>One readout in its own rounded pill, so three facts about the anchor read as three rather than as a sentence.</summary>
	private sealed class Readout
	{
		private readonly TextBlock _text;

		public Readout(byte grey, Brush background)
		{
			_text = OverlayWidgets.Label(string.Empty, 11.0, grey);
			Pill = OverlayWidgets.Plain(new Border
			{
				Background = background,
				CornerRadius = new CornerRadius(9),
				Padding = new Thickness(8, 1, 8, 2),
				VerticalAlignment = VerticalAlignment.Center,
				Child = _text,
			});
		}

		public Border Pill { get; }

		/// <summary>Says <paramref name="value"/>, or takes the pill away when it is empty.</summary>
		public void Fill(string value)
		{
			_text.Text = value;
			Pill.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
		}
	}

	/// <summary>One band of the box model as four strips -- top, bottom, left, right -- since a thickness is four numbers and a stroke is one.</summary>
	private sealed record Band(Rectangle[] Strips);

	/// <summary>
	/// One dimension line: a dark companion, the rose line, a tick at each end, a dashed extension back to each
	/// rectangle it misses, the tie for a moved number, and the number. In drawing order.
	/// </summary>
	private sealed record Leader(Line Contrast, Line Line, Line CapFrom, Line CapTo, Line ExtendFrom, Line ExtendTo, Line Tie, Border Label)
	{
		public IEnumerable<FrameworkElement> Parts => [Contrast, Line, CapFrom, CapTo, ExtendFrom, ExtendTo, Tie, Label];
	}
}

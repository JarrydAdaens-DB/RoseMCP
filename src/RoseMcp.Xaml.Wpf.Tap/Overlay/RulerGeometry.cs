using System.Globalization;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// A rectangle on the marks layer, in the target's client DIPs: the unit margins and padding are written in, so
/// a number here is the number in the markup rather than one the display scale has been applied to.
/// </summary>
internal readonly record struct RulerRect(double Left, double Top, double Width, double Height)
{
	/// <summary>The right edge.</summary>
	public double Right => Left + Width;

	/// <summary>The bottom edge.</summary>
	public double Bottom => Top + Height;
}

/// <summary>The four sides of a thickness, in the order XAML writes them.</summary>
internal readonly record struct RulerEdges(double Left, double Top, double Right, double Bottom);

/// <summary>
/// One axis of a measurement: a separation, or a pair of edge gaps, never both. A nested element is what the mode
/// is most often pointed at, and there the gap being asked about is the overlap -- the distance from the
/// container's edge in to the child's, which is the padding or margin somebody is accounting for.
/// </summary>
/// <param name="Separated">Whether the spans miss each other; touching counts, since flush edges are a gap of zero.</param>
/// <param name="Gap">Separated only: the distance between the facing edges, never negative.</param>
/// <param name="Before">Separated only: the hovered span is left of the anchor, or above it.</param>
/// <param name="Low">Overlapping only: from the anchor's low edge in to the hovered's; negative where it overhangs.</param>
/// <param name="High">Overlapping only: from the anchor's high edge in to the hovered's; negative where it overhangs.</param>
internal readonly record struct RulerAxis(bool Separated, double Gap, bool Before, double Low, double High);

/// <summary>How two rectangles sit: what to call a measurement. The numbers are the answer either way.</summary>
internal enum RulerFit
{
	/// <summary>At least one axis is separated.</summary>
	Apart,

	/// <summary>Both axes overlap, neither rectangle enclosing the other.</summary>
	Overlapping,

	/// <summary>The hovered rectangle is within the anchor.</summary>
	Inside,

	/// <summary>The anchor is within the hovered rectangle.</summary>
	Around,

	/// <summary>The same rectangle.</summary>
	Same,
}

/// <summary>A measurement from the anchor to the hovered element, both axes.</summary>
internal readonly record struct RulerMeasurement(RulerRect Anchor, RulerRect Hovered, RulerAxis Horizontal, RulerAxis Vertical, RulerFit Fit);

/// <summary>
/// The bands of an element's box model, outermost first. The element's own rectangle is <see cref="Border"/>:
/// its render size takes in the border and the padding and leaves out the margin, so the margin is the only band
/// that grows outwards.
/// </summary>
internal readonly record struct RulerBands(RulerRect Margin, RulerRect Border, RulerRect Padding, RulerRect Content);

/// <summary>
/// The geometry behind the rulers: the gaps between two rectangles, the bands of one element's box model, where a
/// dimension line's number goes, and how a measurement is written down. A port of the in-box tap's
/// <c>tap_measure.h</c> and the arithmetic of <c>tap_tool_rulers.h</c>, number for number and word for word.
/// <para>
/// Names nothing from WPF, so what a measurement means can be read, and tested, apart from the code that draws
/// one: "the gap" has no single answer once two rectangles overlap, and that is the half worth reading alone.
/// </para>
/// </summary>
internal static class RulerGeometry
{
	/// <summary>
	/// How far a number sits off the end of its line, and how far a label is pushed each time it lands on one
	/// already placed. One number for both, so a moved label sits a clear row from its neighbour rather than at a
	/// second spacing nothing else uses.
	/// </summary>
	public const double LabelGap = 3.0;

	/// <summary>
	/// How many times a label may be pushed before it is drawn where it is. Four dimension lines can need three
	/// moves between them; a cap past that is only reached by pushing a label off the window, which is worse than
	/// a crowded one.
	/// </summary>
	public const int LabelAttempts = 6;

	/// <summary>
	/// How much line has to show either side of a number on it. Below this the number goes past the line's end,
	/// because what it would cover are the ends, where the extension lines turn off to the edges being measured.
	/// </summary>
	public const double EndRoom = 6.0;

	/// <summary>One axis of a measurement, from the anchor's span to the hovered span.</summary>
	public static RulerAxis MeasureAxis(double anchorLow, double anchorHigh, double hoveredLow, double hoveredHigh)
	{
		if (hoveredLow >= anchorHigh) return new RulerAxis(Separated: true, Gap: hoveredLow - anchorHigh, Before: false, Low: 0, High: 0);
		if (anchorLow >= hoveredHigh) return new RulerAxis(Separated: true, Gap: anchorLow - hoveredHigh, Before: true, Low: 0, High: 0);

		return new RulerAxis(Separated: false, Gap: 0, Before: false, Low: hoveredLow - anchorLow, High: anchorHigh - hoveredHigh);
	}

	/// <summary>What to call the way two measured axes sit.</summary>
	public static RulerFit MeasureFit(RulerAxis horizontal, RulerAxis vertical)
	{
		if (horizontal.Separated || vertical.Separated) return RulerFit.Apart;

		var same = horizontal.Low == 0.0 && horizontal.High == 0.0 && vertical.Low == 0.0 && vertical.High == 0.0;
		if (same) return RulerFit.Same;

		var inside = horizontal.Low >= 0.0 && horizontal.High >= 0.0 && vertical.Low >= 0.0 && vertical.High >= 0.0;
		if (inside) return RulerFit.Inside;

		var around = horizontal.Low <= 0.0 && horizontal.High <= 0.0 && vertical.Low <= 0.0 && vertical.High <= 0.0;
		return around ? RulerFit.Around : RulerFit.Overlapping;
	}

	/// <summary>The measurement from <paramref name="anchor"/> to <paramref name="hovered"/>.</summary>
	public static RulerMeasurement Measure(RulerRect anchor, RulerRect hovered)
	{
		var horizontal = MeasureAxis(anchor.Left, anchor.Right, hovered.Left, hovered.Right);
		var vertical = MeasureAxis(anchor.Top, anchor.Bottom, hovered.Top, hovered.Bottom);
		return new RulerMeasurement(anchor, hovered, horizontal, vertical, MeasureFit(horizontal, vertical));
	}

	/// <summary>
	/// Where one axis's dimension lines sit on the other axis: inside the band the two rectangles share when they
	/// share one, since a line drawn where both elements are needs no explaining; otherwise midway between their
	/// facing edges, inside neither, so the caller draws the dashed extensions back to each.
	/// </summary>
	public static double LeaderCross(double anchorLow, double anchorHigh, double hoveredLow, double hoveredHigh)
	{
		var sharedLow = Math.Max(anchorLow, hoveredLow);
		var sharedHigh = Math.Min(anchorHigh, hoveredHigh);
		if (sharedHigh >= sharedLow) return (sharedLow + sharedHigh) / 2.0;

		if (hoveredLow >= anchorHigh) return (anchorHigh + hoveredLow) / 2.0;
		return (hoveredHigh + anchorLow) / 2.0;
	}

	/// <summary>A rectangle grown by a thickness, which is what a margin does: the band outside the element's own rectangle is the space the margin took.</summary>
	public static RulerRect Grow(RulerRect rect, RulerEdges edges) =>
		new(rect.Left - edges.Left, rect.Top - edges.Top, rect.Width + edges.Left + edges.Right, rect.Height + edges.Top + edges.Bottom);

	/// <summary>
	/// A rectangle shrunk by a thickness, never past nothing: an element constrained below the size it asked for
	/// can have a padding wider than it is, and a negative extent would hang off the wrong side.
	/// </summary>
	public static RulerRect Shrink(RulerRect rect, RulerEdges edges)
	{
		var width = Math.Max(0.0, rect.Width - edges.Left - edges.Right);
		var height = Math.Max(0.0, rect.Height - edges.Top - edges.Bottom);
		return new RulerRect(rect.Left + edges.Left, rect.Top + edges.Top, width, height);
	}

	/// <summary>The box model's bands around an element whose own rectangle is <paramref name="border"/>.</summary>
	public static RulerBands BoxModel(RulerRect border, RulerEdges margin, RulerEdges borderThickness, RulerEdges padding)
	{
		var inner = Shrink(border, borderThickness);
		return new RulerBands(Grow(border, margin), border, inner, Shrink(inner, padding));
	}

	/// <summary>
	/// The four strips of the frame between <paramref name="outer"/> and <paramref name="inner"/>: top and bottom
	/// run the full width and the sides fill between them, so no two strips meet at a corner, where overlapping
	/// fills would draw a darker square. A strip of no width or height is null, and is not drawn.
	/// </summary>
	public static RulerRect?[] Frame(RulerRect outer, RulerRect inner) =>
	[
		Strip(outer.Left, outer.Top, outer.Width, inner.Top - outer.Top),
		Strip(outer.Left, inner.Bottom, outer.Width, outer.Bottom - inner.Bottom),
		Strip(outer.Left, inner.Top, inner.Left - outer.Left, inner.Height),
		Strip(inner.Right, inner.Top, outer.Right - inner.Right, inner.Height),
	];

	/// <summary>
	/// Where a dimension line's number goes, and whether it had to be pushed off its line.
	/// <para>
	/// Along the line it is centred where the line can hold it with <see cref="EndRoom"/> showing each side, and
	/// otherwise put past the end away from the anchor's middle -- which puts a left inset's number left of what
	/// it measures and a right inset's right of it, rather than both in the middle colliding. Across the line it
	/// is centred. Where it lands on a label already placed it is pushed perpendicular to its line -- up for a
	/// horizontal line, right for a vertical one -- because sliding along the line would slide it off what it
	/// measures. The last attempt is taken whatever it lands on: a number in a crowd is still readable, and one
	/// silently missing is not.
	/// </para>
	/// </summary>
	/// <param name="width">The label's measured width.</param>
	/// <param name="height">The label's measured height.</param>
	/// <param name="horizontal">Whether the dimension line runs horizontally.</param>
	/// <param name="from">The line's start along its axis, on the anchor's edge.</param>
	/// <param name="to">The line's end along its axis, on the hovered element's edge.</param>
	/// <param name="cross">Where the line sits on the other axis.</param>
	/// <param name="anchor">The anchor's rectangle.</param>
	/// <param name="placed">The labels and captions already on screen for this measurement; the result is added to it.</param>
	/// <param name="moved">Whether the label was pushed off its line, which earns it a tie line back.</param>
	public static RulerRect PlaceLabel(
		double width,
		double height,
		bool horizontal,
		double from,
		double to,
		double cross,
		RulerRect anchor,
		List<RulerRect> placed,
		out bool moved)
	{
		var low = Math.Min(from, to);
		var high = Math.Max(from, to);
		var middle = (from + to) / 2.0;

		var along = horizontal ? width : height;
		var fits = along + (2.0 * EndRoom) <= high - low;

		var centre = horizontal ? anchor.Left + (anchor.Width / 2.0) : anchor.Top + (anchor.Height / 2.0);
		var outwardIsLow = middle < centre;

		double lengthways;
		if (fits) lengthways = middle - (along / 2.0);
		else if (outwardIsLow) lengthways = low - LabelGap - along;
		else lengthways = high + LabelGap;

		var centred = cross - ((horizontal ? height : width) / 2.0);
		var sideways = centred;

		for (var attempt = 0; ; attempt++)
		{
			var rect = horizontal
				? new RulerRect(lengthways, sideways, width, height)
				: new RulerRect(sideways, lengthways, width, height);

			if (!Overlaps(rect, placed) || attempt >= LabelAttempts)
			{
				placed.Add(rect);
				moved = sideways != centred;
				return rect;
			}

			if (horizontal) sideways -= height + LabelGap;
			else sideways += width + LabelGap;
		}
	}

	/// <summary>
	/// The tie line from a moved label back to the point it labels, leaving from the label's own edge rather than
	/// its centre so it never runs under the number: X1, Y1, X2, Y2.
	/// </summary>
	public static (double X1, double Y1, double X2, double Y2) Tie(RulerRect label, bool horizontal, double from, double to, double cross)
	{
		var middle = (from + to) / 2.0;
		return horizontal
			? (label.Left + (label.Width / 2.0), label.Bottom, middle, cross)
			: (label.Left, label.Top + (label.Height / 2.0), cross, middle);
	}

	/// <summary>
	/// Whether <paramref name="candidate"/> would land on a rectangle in <paramref name="placed"/>, with
	/// <see cref="LabelGap"/> between them, so two labels that merely touch still read as two numbers.
	/// </summary>
	public static bool Overlaps(RulerRect candidate, IEnumerable<RulerRect> placed)
	{
		foreach (var other in placed)
		{
			var clear = candidate.Right + LabelGap <= other.Left
				|| other.Right + LabelGap <= candidate.Left
				|| candidate.Bottom + LabelGap <= other.Top
				|| other.Bottom + LabelGap <= candidate.Top;

			if (!clear) return true;
		}

		return false;
	}

	/// <summary>
	/// A measurement as it is written down: rounded to a tenth, a whole number keeping no decimal. Rounding 12.5
	/// to 12 would be a confident wrong answer about the exact discrepancy somebody is hunting.
	/// </summary>
	public static string Number(double value)
	{
		// Adding zero turns a negative zero into zero, so a rounding of -0.04 reads 0 rather than -0.
		var rounded = (Math.Round(value * 10.0, MidpointRounding.AwayFromZero) / 10.0) + 0.0;
		return rounded.ToString(rounded == Math.Floor(rounded) ? "0" : "0.0", CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// A thickness as all four sides, always, in the order XAML writes them. Not XAML's shorthands: somebody
	/// reading this is accounting for a few pixels, which is when guessing whether one number covers one side or
	/// four is not good enough.
	/// </summary>
	public static string Thick(RulerEdges edges) =>
		Number(edges.Left) + "," + Number(edges.Top) + "," + Number(edges.Right) + "," + Number(edges.Bottom);

	/// <summary>
	/// One axis as a person would say it: a gap where the two miss each other, and where they overlap, how far
	/// apart each pair of edges is.
	/// </summary>
	public static string AxisWords(RulerAxis axis, string direction, string low, string high)
	{
		if (axis.Separated) return Number(axis.Gap) + " px apart " + direction;

		return "their " + low + " edges " + Number(axis.Low) + " px apart and their " + high + " edges " + Number(axis.High) + " px apart";
	}

	/// <summary>One axis as the readout's numbers: the gap alone, or both edges' distances.</summary>
	public static string AxisNumbers(RulerAxis axis) =>
		axis.Separated ? Number(axis.Gap) : Number(axis.Low) + " / " + Number(axis.High);

	/// <summary>The pinned measurement as a sentence naming both elements, for Ask to send to an agent.</summary>
	public static string PinnedWords(string anchor, string other, RulerMeasurement measurement) =>
		"the measurement from " + anchor + " to " + other + ": "
		+ AxisWords(measurement.Horizontal, "horizontally", "left", "right") + "; "
		+ AxisWords(measurement.Vertical, "vertically", "top", "bottom");

	/// <summary>The pinned measurement as the readout's pill: <c>Pinned to X: ↔ h  ↕ v</c>, with two spaces between the axes.</summary>
	public static string PinnedPill(string other, RulerMeasurement measurement) =>
		"Pinned to " + other + ": \u2194 " + AxisNumbers(measurement.Horizontal) + "  \u2195 " + AxisNumbers(measurement.Vertical);

	private static RulerRect? Strip(double left, double top, double width, double height) =>
		width <= 0.0 || height <= 0.0 ? null : new RulerRect(left, top, width, height);
}

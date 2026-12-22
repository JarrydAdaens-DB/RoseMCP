using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.UnitTests;

/// <summary>
/// The WPF tap's rulers geometry, compiled in from the tap's own source: what a measurement between two rectangles
/// is, the box model's bands, where a dimension line's number goes, and the words the readout and Ask say. Each
/// number and sentence is the in-box tap's (<c>tap_measure.h</c>, <c>tap_tool_rulers.h</c>), because a person
/// moving between a UWP app and a WPF one is reading the same toolbar.
/// </summary>
public sealed class WpfRulerGeometryTests
{
	/// <summary>
	/// An element nested inside the anchor is measured as two insets per axis, which for a child of a padded
	/// border are the padding: the probe's Caption inside its Pane, 24 all round.
	/// </summary>
	[Test]
	public async Task Measures_a_nested_element_as_its_insets_on_every_side()
	{
		await Task.CompletedTask;

		var measurement = RulerGeometry.Measure(new RulerRect(10, 10, 200, 80), new RulerRect(34, 34, 152, 32));

		measurement.Horizontal.Separated.ShouldBeFalse();
		measurement.Horizontal.Low.ShouldBe(24);
		measurement.Horizontal.High.ShouldBe(24);
		measurement.Vertical.Low.ShouldBe(24);
		measurement.Vertical.High.ShouldBe(24);
		measurement.Fit.ShouldBe(RulerFit.Inside);
	}

	/// <summary>
	/// Rectangles that miss on an axis are a gap on it, with the side the hovered one is on; flush edges are a
	/// gap of zero, which is a real answer, and an overhang is a negative inset rather than a gap.
	/// </summary>
	[Test]
	public async Task Measures_a_gap_on_the_side_it_is_on_and_flush_edges_as_zero()
	{
		await Task.CompletedTask;

		var right = RulerGeometry.Measure(new RulerRect(0, 0, 10, 10), new RulerRect(15, 0, 10, 10));
		right.Horizontal.ShouldBe(new RulerAxis(Separated: true, Gap: 5, Before: false, Low: 0, High: 0));
		right.Vertical.Separated.ShouldBeFalse();
		right.Fit.ShouldBe(RulerFit.Apart);

		var above = RulerGeometry.Measure(new RulerRect(0, 20, 10, 10), new RulerRect(0, 0, 10, 12));
		above.Vertical.ShouldBe(new RulerAxis(Separated: true, Gap: 8, Before: true, Low: 0, High: 0));

		var flush = RulerGeometry.MeasureAxis(0, 10, 10, 20);
		flush.Separated.ShouldBeTrue();
		flush.Gap.ShouldBe(0);

		var overhang = RulerGeometry.Measure(new RulerRect(10, 10, 10, 10), new RulerRect(5, 12, 20, 4));
		overhang.Horizontal.Low.ShouldBe(-5);
		overhang.Horizontal.High.ShouldBe(-5);
		overhang.Fit.ShouldBe(RulerFit.Overlapping);

		RulerGeometry.Measure(new RulerRect(1, 2, 3, 4), new RulerRect(1, 2, 3, 4)).Fit.ShouldBe(RulerFit.Same);
		RulerGeometry.Measure(new RulerRect(5, 5, 2, 2), new RulerRect(0, 0, 20, 20)).Fit.ShouldBe(RulerFit.Around);
	}

	/// <summary>A dimension line sits in the middle of the band two rectangles share, or midway between their facing edges where they share none.</summary>
	[Test]
	public async Task Puts_a_dimension_line_in_the_shared_band_or_midway_between_the_edges()
	{
		await Task.CompletedTask;

		RulerGeometry.LeaderCross(0, 100, 40, 60).ShouldBe(50);
		RulerGeometry.LeaderCross(0, 10, 20, 30).ShouldBe(15);
		RulerGeometry.LeaderCross(20, 30, 0, 10).ShouldBe(15);
	}

	/// <summary>
	/// The box model grows outward by the margin and shrinks inward by the border then the padding, never past
	/// nothing; a band's frame is four strips that never share a corner, and a side of no thickness is not drawn.
	/// </summary>
	[Test]
	public async Task Bands_the_box_model_as_corner_free_strips()
	{
		await Task.CompletedTask;

		var bands = RulerGeometry.BoxModel(new RulerRect(10, 10, 100, 50), new RulerEdges(0, 0, 0, 12), new RulerEdges(1, 1, 1, 1), new RulerEdges(24, 24, 24, 24));

		bands.Margin.ShouldBe(new RulerRect(10, 10, 100, 62));
		bands.Border.ShouldBe(new RulerRect(10, 10, 100, 50));
		bands.Padding.ShouldBe(new RulerRect(11, 11, 98, 48));
		bands.Content.ShouldBe(new RulerRect(35, 35, 50, 0));

		var margin = RulerGeometry.Frame(bands.Margin, bands.Border);
		margin[0].ShouldBeNull("no top margin");
		margin[1].ShouldBe(new RulerRect(10, 60, 100, 12));
		margin[2].ShouldBeNull("no left margin");
		margin[3].ShouldBeNull("no right margin");

		var border = RulerGeometry.Frame(bands.Border, bands.Padding);
		border[0].ShouldBe(new RulerRect(10, 10, 100, 1), "top and bottom run the full width");
		border[2].ShouldBe(new RulerRect(10, 11, 1, 48), "the sides fill between them");
	}

	/// <summary>Numbers keep one decimal only where they have one, and a negative zero reads as zero.</summary>
	[Test]
	public async Task Writes_a_number_to_a_tenth_with_no_decimal_when_whole()
	{
		await Task.CompletedTask;

		RulerGeometry.Number(12).ShouldBe("12");
		RulerGeometry.Number(12.5).ShouldBe("12.5");
		RulerGeometry.Number(12.04).ShouldBe("12");
		RulerGeometry.Number(-3.5).ShouldBe("-3.5");
		RulerGeometry.Number(-0.04).ShouldBe("0");
		RulerGeometry.Thick(new RulerEdges(0, 0, 0, 12)).ShouldBe("0,0,0,12");
	}

	/// <summary>The pinned measurement in the in-box tap's words: the sentence Ask sends, and the readout's pill.</summary>
	[Test]
	public async Task Says_a_pinned_measurement_as_the_in_box_tap_does()
	{
		await Task.CompletedTask;

		var inside = RulerGeometry.Measure(new RulerRect(10, 10, 200, 80), new RulerRect(34, 34, 152, 32));
		RulerGeometry.PinnedWords("Border \u00B7 Pane", "TextBlock \u00B7 Caption", inside).ShouldBe(
			"the measurement from Border \u00B7 Pane to TextBlock \u00B7 Caption: their left edges 24 px apart and their right edges 24 px apart; "
			+ "their top edges 24 px apart and their bottom edges 24 px apart");
		RulerGeometry.PinnedPill("TextBlock \u00B7 Caption", inside).ShouldBe("Pinned to TextBlock \u00B7 Caption: \u2194 24 / 24  \u2195 24 / 24");

		var apart = RulerGeometry.Measure(new RulerRect(0, 0, 10, 10), new RulerRect(15, 30, 10, 10));
		RulerGeometry.PinnedWords("Border", "Button", apart).ShouldBe("the measurement from Border to Button: 5 px apart horizontally; 20 px apart vertically");
		RulerGeometry.PinnedPill("Button", apart).ShouldBe("Pinned to Button: \u2194 5  \u2195 20");
	}

	/// <summary>
	/// A number is centred on a line long enough to hold it with its ends showing, and otherwise goes past the end
	/// away from the anchor's middle; across the line it is centred.
	/// </summary>
	[Test]
	public async Task Centres_a_number_on_its_line_or_puts_it_past_the_end_away_from_the_anchor()
	{
		await Task.CompletedTask;

		var anchor = new RulerRect(0, 0, 200, 100);

		var placed = new List<RulerRect>();
		var centred = RulerGeometry.PlaceLabel(20, 18, horizontal: true, from: 0, to: 100, cross: 50, anchor, placed, out var moved);
		centred.ShouldBe(new RulerRect(40, 41, 20, 18));
		moved.ShouldBeFalse();
		placed.ShouldHaveSingleItem();

		// A 24-wide inset at the left: the line is 24 long, too short for a 20-wide number and two ends of 6.
		var left = RulerGeometry.PlaceLabel(20, 18, horizontal: true, from: 0, to: 24, cross: 50, anchor, [], out _);
		left.Left.ShouldBe(-23, "past the low end, a gap of 3 away");

		var right = RulerGeometry.PlaceLabel(20, 18, horizontal: true, from: 200, to: 176, cross: 50, anchor, [], out _);
		right.Left.ShouldBe(203, "past the high end, a gap of 3 away");

		var vertical = RulerGeometry.PlaceLabel(20, 18, horizontal: false, from: 0, to: 24, cross: 100, anchor, [], out _);
		vertical.ShouldBe(new RulerRect(90, -21, 20, 18));
	}

	/// <summary>
	/// A number that lands on one already placed is pushed off its line -- up for a horizontal line, right for a
	/// vertical one -- and says it moved, which earns it a tie line from its near edge; after six pushes it is
	/// drawn where it lands.
	/// </summary>
	[Test]
	public async Task Pushes_a_colliding_number_off_its_line_and_ties_it_back()
	{
		await Task.CompletedTask;

		var anchor = new RulerRect(0, 0, 200, 100);
		var placed = new List<RulerRect> { new(40, 41, 20, 18) };

		var pushed = RulerGeometry.PlaceLabel(20, 18, horizontal: true, from: 0, to: 100, cross: 50, anchor, placed, out var moved);
		pushed.ShouldBe(new RulerRect(40, 20, 20, 18));
		moved.ShouldBeTrue();
		RulerGeometry.Tie(pushed, horizontal: true, from: 0, to: 100, cross: 50).ShouldBe((50.0, 38.0, 50.0, 50.0));

		var sideways = RulerGeometry.PlaceLabel(20, 18, horizontal: false, from: 0, to: 100, cross: 100, anchor, [new(90, 41, 20, 18)], out var movedRight);
		sideways.ShouldBe(new RulerRect(113, 41, 20, 18));
		movedRight.ShouldBeTrue();
		RulerGeometry.Tie(sideways, horizontal: false, from: 0, to: 100, cross: 100).ShouldBe((113.0, 50.0, 100.0, 50.0));

		var everywhere = Enumerable.Range(0, 10).Select(step => new RulerRect(40, 41 - (step * 21), 20, 18)).ToList();
		var crowded = RulerGeometry.PlaceLabel(20, 18, horizontal: true, from: 0, to: 100, cross: 50, anchor, everywhere, out _);
		crowded.Top.ShouldBe(41 - (6 * 21), "the sixth push is taken whatever it lands on");
	}
}

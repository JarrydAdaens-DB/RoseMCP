using System.Globalization;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>What one press of Ask sends: what kind of thing it is about, a sentence a person can read, and what it names.</summary>
/// <param name="Kind"><c>measurement</c>, <c>colour</c> or <c>element</c>.</param>
/// <param name="Readable">The sentence the Inspector's note opens with.</param>
/// <param name="Element">The element it is about, or 0.</param>
/// <param name="Other">A second element, for a measurement between two, or 0.</param>
/// <param name="Colour">The colour it is about, as <c>#RRGGBB</c>, or empty.</param>
internal sealed record AskSubject(string Kind, string Readable, ulong Element, ulong Other, string Colour);

/// <summary>
/// The Ask chip: leaves a question about what is on screen for the host to collect, which opens the Inspector
/// with a note about it -- the in-box tap's <c>AskAbout</c> and <c>Ask</c> (<c>tap_overlay.h</c>).
/// <para>
/// What it asks about is chosen in the order a person most likely means it: a pinned measurement is something
/// they did on purpose and held still to send; the lens's colour is what they are looking at while it is on; the
/// pick is what they selected. Only a click on the chip raises a question -- nothing the app does reaches it.
/// </para>
/// <para>
/// The chip wears the accent from the press until the host collects it, which is the one way the toolbar can say
/// a press arrived, and is disabled with nothing to ask about. The lens counts before it has read a colour, as it
/// does natively: nothing redraws the toolbar when its first capture lands, so a press before then sends the next
/// thing on the list, or nothing.
/// </para>
/// </summary>
internal sealed class AskTool : OverlayTool
{
	/// <summary>
	/// The pinned measurement, where the Rulers tool has one: set by that tool, read here only while Rulers is the
	/// mode. Null, or answering null, where nothing is pinned. Its <see cref="AskSubject.Kind"/> is
	/// <c>measurement</c>, its sentence the pinned words, its element the anchor and its other the pinned element.
	/// </summary>
	public static Func<AskSubject?>? Measurement { get; set; }

	public override IEnumerable<KeyValuePair<ToolbarChipKind, ChipTool>> Chips =>
	[
		new(ToolbarChipKind.Ask, new ChipTool
		{
			Clicked = Ask,
			IsLit = () => AskLatch.Current.Waiting,
			IsEnabled = () => OverlayState.Current.Zoom == ZoomKind.Lens || About() is not null,
		}),
	];

	/// <summary>
	/// Draws the chip again from the latch, on the overlay's UI thread and without waiting for it: called from the
	/// pipe's thread when the host collects a press, and when a session ends and the press is forgotten.
	/// </summary>
	public static void Relight()
	{
		var dispatcher = TapOverlay.Current?.Dispatcher ?? UiThread.Main;
		UiThread.Post(dispatcher, () => Guard.Run("Ask relight", () =>
		{
			var state = OverlayState.Current;
			state.AskWaiting = AskLatch.Current.Waiting;
			state.Refresh();
		}));
	}

	/// <summary>What a press would send now, or null where there is nothing to ask about.</summary>
	public static AskSubject? About()
	{
		var state = OverlayState.Current;
		if (state.Mode == PointerMode.Rulers && Measurement?.Invoke() is { } measured) return measured;

		if (ZoomTool.Colour(out var hex, out var at))
		{
			var readable = string.Create(
				CultureInfo.InvariantCulture,
				$"the colour {hex} under the pixel lens, at {(int)at.X},{(int)at.Y} in the app's window");
			return new AskSubject("colour", readable, 0, 0, hex);
		}

		var pick = Pick.Current;
		if (pick.Has && pick.Element is { } element)
		{
			return new AskSubject("element", $"the element {MarkWidgets.Describe(element)} picked in the app", pick.PreferredHandle, 0, string.Empty);
		}

		return null;
	}

	private static void Ask()
	{
		if (About() is not { } subject) return;

		AskLatch.Current.Raise(subject.Kind, subject.Readable, subject.Element, subject.Other, subject.Colour);
		TapLog.Write($"Asked about {subject.Readable}.");

		var state = OverlayState.Current;
		state.AskWaiting = true;
		state.Refresh();
	}
}

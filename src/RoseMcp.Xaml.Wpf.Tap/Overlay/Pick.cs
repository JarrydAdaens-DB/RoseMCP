using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The pick: which element is selected, the marks that say so, and what a later request is told about it --
/// the in-box tap's <c>RosePick</c>. A state object rather than a tool, because two modes read it: Select puts
/// a pick here by clicking and Rulers measures from it.
/// <para>
/// It owns the marks as well as the data, on purpose: the box, the badge and the fade are how the pick is said,
/// and a pick whose record and whose mark can disagree is the failure the two exist to prevent. It also draws
/// the hover mark, which every pointer mode shows.
/// </para>
/// <para>
/// The record outlives the overlay -- a session ending, or the covered window closing and the overlay coming
/// back over another -- because it belongs to the person using the app. The marks and every subscription on the
/// picked element belong to the overlay they are drawn on and go with it, so nothing of this copy of the tap is
/// left hanging off the app's elements once it is stopped. UI thread only, the overlay's.
/// </para>
/// </summary>
internal sealed class Pick
{
	/// <summary>
	/// What the host is told when a pick went away by itself, word for word as the in-box taps say it, since a
	/// caller matches on it.
	/// </summary>
	public const string GoneText = "The selected element was removed from the visual tree, so the selection was cleared. "
		+ "Something in the app took it away -- a navigation, a collapsed panel, a recycled list container. "
		+ "Read the tree again and select what you want from it.";

	// How strong the resting pick is with the pointer inside it, and elsewhere: loud enough to read when looked
	// for, and faint enough to live with over a large container for as long as the selection lasts.
	private const double SelectionNear = 0.50;
	private const double SelectionFar = 0.10;

	private readonly EventHandler _layoutUpdated;
	private readonly RoutedEventHandler _unloaded;
	private TapOverlay? _overlay;
	private Grid? _hoverBox;
	private Border? _hoverBadge;
	private Grid? _selectBox;
	private Border? _selectBadge;
	private Canvas? _selectGroup;
	private Fader? _fade;
	private UIElement? _watched;
	private UIElement? _hovered;
	private HwndSource? _liftedOver;
	private bool _updating;
	private bool _overSelection;
	private Rect _selectionRect = Rect.Empty;

	private Pick()
	{
		_layoutUpdated = (_, _) => Guard.Run("following the pick", Remeasure);
		_unloaded = (_, _) => Guard.Run("noticing the pick leave the tree", () => ClearIfGone());
	}

	/// <summary>The one pick, for the life of this copy of the tap.</summary>
	public static Pick Current { get; } = new();

	/// <summary>Raised after the pick changes, is cleared, or its element moves: what Rulers redraws its bands on.</summary>
	public event Action? Changed;

	/// <summary>Whether something is picked. An element that could not be measured is still picked: "drawn nothing" and "nothing is selected" are two facts.</summary>
	public bool Has { get; private set; }

	/// <summary>The picked element, or null.</summary>
	public UIElement? Element { get; private set; }

	/// <summary>The picked element's handle, the topmost candidate's, which is what the host reports as the selection; 0 with no pick.</summary>
	public ulong Handle { get; private set; }

	/// <summary>
	/// The candidate Just my XAML preferred when the pick was taken by clicking: the topmost from the app's own
	/// markup, else the topmost. What the in-box taps keep inside the tap -- for Ask -- while the host reports the
	/// topmost candidate whatever the toggle says.
	/// </summary>
	public ulong PreferredHandle { get; private set; }

	/// <summary>The picked element's rectangle on the marks layer, without its badge, or empty where it could not be measured. What a measurement is taken from.</summary>
	public Rect AnchorRect { get; private set; } = Rect.Empty;

	/// <summary>The candidate rows, topmost first, each ending in a newline: the second half of a <c>selection</c> reply.</summary>
	public string Rows { get; private set; } = string.Empty;

	/// <summary>Why the last pick went away by itself, or empty. Retired by the next pick, since it exists to explain an empty selection.</summary>
	public string GoneReason { get; private set; } = string.Empty;

	/// <summary>The badges the marks put at the top-left of an element, which a measurement must not draw a number over.</summary>
	public IEnumerable<Border> Captions => new[] { _selectBadge, _hoverBadge }.OfType<Border>();

	/// <summary>The element the hover mark is on, or null.</summary>
	public UIElement? Hovered => _hovered;

	/// <summary>
	/// Draws the hover mark over <paramref name="element"/>, dashed and thin so it never reads as the pick, or
	/// takes it away for null.
	/// </summary>
	public void Hover(UIElement? element)
	{
		_hovered = element;
		if (_hoverBox is null || _hoverBadge is null || _overlay is null) return;

		var bounds = element is not null && _overlay.Marks.TryGetBounds(element, _overlay.TargetHandle, out var rect) ? rect : (Rect?)null;
		MarkWidgets.Place(_hoverBox, _hoverBadge, bounds, element is null ? string.Empty : MarkWidgets.Describe(element));
		Lift();
	}

	/// <summary>
	/// Takes a pick of the element the pointer is at, recording the whole stack under <paramref name="screen"/>,
	/// topmost first. Just my XAML picks which candidate is <see cref="PreferredHandle"/>; the rows stay in hit
	/// order, and the topmost is the selection the host reports.
	/// </summary>
	public bool TakeAt(TapOverlay overlay, UIElement element, Point screen, bool includeAll)
	{
		var rows = new StringBuilder();
		var written = 0;
		ulong topmost = 0;
		ulong topmostApp = 0;
		UIElement? topElement = null;

		foreach (var candidate in TapHitTest.Under(overlay, screen, includeAll))
		{
			if (!overlay.Marks.TryGetBounds(candidate, overlay.TargetHandle, out _)) continue;
			if (written >= TapHitTest.StackLimit) break;

			var handle = WriteCandidate(rows, candidate);
			if (topmost == 0)
			{
				topmost = handle;
				topElement = candidate;
			}

			if (topmostApp == 0 && AppMarkup.IsAppXaml(candidate)) topmostApp = handle;
			written++;
		}

		// The hit test found nothing usable but something was picked, so say that much.
		if (written == 0)
		{
			topmost = WriteCandidate(rows, element);
			topElement = element;
		}

		var preferred = OverlayState.Current.JustMyXaml && topmostApp != 0 ? topmostApp : topmost;
		TapLog.Write($"Picked {MarkWidgets.Describe(topElement!)} with {written} candidate(s) under the pointer.");
		return Take(topElement!, topmost, preferred, rows.ToString());
	}

	/// <summary>
	/// Takes a pick of an element named outright -- by handle, from the tree -- recording it and its ancestors
	/// outwards, at most <see cref="TapHitTest.StackLimit"/>. Just my XAML does not apply: the caller named one
	/// element exactly, and overriding that would answer a question nobody asked.
	/// </summary>
	public bool TakeNamed(UIElement element)
	{
		var rows = new StringBuilder();
		var written = 0;
		for (DependencyObject? node = element; node is not null && written < TapHitTest.StackLimit; node = VisualTreeHelper.GetParent(node))
		{
			if (node is not UIElement candidate) continue;

			WriteCandidate(rows, candidate);
			written++;
		}

		var handle = TapHandles.For(element);
		TapLog.Write($"Picked {MarkWidgets.Describe(element)} by handle, with {written} row(s) from the tree.");
		return Take(element, handle, handle, rows.ToString());
	}

	/// <summary>
	/// Clears the pick: the mark and the record together. <paramref name="goneReason"/> is kept for the host
	/// where the pick went away by itself; a deliberate deselect passes null. True when there was a pick.
	/// </summary>
	public bool Clear(string? goneReason)
	{
		var had = Has;

		Watch(null);
		Has = false;
		Element = null;
		Handle = 0;
		PreferredHandle = 0;
		AnchorRect = Rect.Empty;
		Rows = string.Empty;
		_selectionRect = Rect.Empty;
		_overSelection = false;
		ShowSelection();

		if (goneReason is not null && had) GoneReason = goneReason;

		OverlayState.Current.HasPick = false;
		Guard.Run("pick listeners", () => Changed?.Invoke());
		return had;
	}

	/// <summary>
	/// Deselect, from the chip or the pipe: cancels a countdown and clears the pick, saying no reason, because
	/// whoever asked does not need telling. True when there was a pick.
	/// </summary>
	public bool Deselect()
	{
		PointerModes.Countdown?.Cancel();
		var had = Clear(null);
		TapLog.Write(had ? "The pick was cleared." : "Deselect, with nothing picked.");
		return had;
	}

	/// <summary>
	/// Clears the pick with <see cref="GoneText"/> when its element has left the app's visual tree -- no
	/// presentation source any more -- and says whether it did. Asked on the element's Unloaded, on every layout
	/// pass while something is picked, and before a selection is reported, so a removal is never missed. The
	/// same instance coming back later is a different question: the pick went with the removal.
	/// </summary>
	public bool ClearIfGone()
	{
		if (!Has || Element is not { } element) return false;
		if (!element.CheckAccess()) return false;
		if (PresentationSource.FromVisual(element) is { IsDisposed: false }) return false;

		TapLog.Write($"The picked {MarkWidgets.Describe(element)} left the visual tree, so the pick was cleared.");
		return Clear(GoneText);
	}

	/// <summary>
	/// Builds the marks on <paramref name="overlay"/>'s layer and, where something is already picked, draws it
	/// and watches it again. Called as the overlay goes up.
	/// </summary>
	public void Attach(TapOverlay overlay)
	{
		_overlay = overlay;

		_hoverBox = MarkWidgets.Outline(1.0, dashed: true);
		_hoverBadge = MarkWidgets.Badge();

		// The resting pick is drawn at the strength it should have when looked at, and its group's opacity
		// carries the proximity fade, so box and badge fade together.
		_selectBox = MarkWidgets.Outline(2.0, dashed: false, 0xFF, 0x33);
		_selectBadge = MarkWidgets.Badge();
		_selectGroup = OverlayWidgets.Plain(new Canvas { IsHitTestVisible = false, Opacity = SelectionNear });
		_selectGroup.Children.Add(_selectBox);
		_selectGroup.Children.Add(_selectBadge);
		_fade = new Fader(_selectGroup);

		overlay.Marks.Marks.Children.Add(_selectGroup);
		overlay.Marks.Marks.Children.Add(_hoverBox);
		overlay.Marks.Marks.Children.Add(_hoverBadge);

		overlay.Input.PointerMoved += PointerMoved;
		overlay.Moved += OverlayMoved;

		if (Has && Element is { } element && element.CheckAccess() && !ClearIfGone())
		{
			Watch(element);
			Remeasure(force: true);
		}

		OverlayState.Current.HasPick = Has;
	}

	/// <summary>Takes the marks off <paramref name="overlay"/> and stops watching the picked element. The record stays.</summary>
	public void Detach(TapOverlay overlay)
	{
		if (!ReferenceEquals(_overlay, overlay)) return;

		Watch(null);
		overlay.Input.PointerMoved -= PointerMoved;
		overlay.Moved -= OverlayMoved;
		overlay.Marks.Marks.Children.Remove(_selectGroup);
		overlay.Marks.Marks.Children.Remove(_hoverBox);
		overlay.Marks.Marks.Children.Remove(_hoverBadge);
		_hovered = null;
		_liftedOver = null;
		_hoverBox = _selectBox = null;
		_hoverBadge = _selectBadge = null;
		_selectGroup = null;
		_fade = null;
		_overlay = null;
	}

	/// <summary>The candidate row for <paramref name="element"/>, appended to <paramref name="rows"/>, and its handle.</summary>
	public static ulong WriteCandidate(StringBuilder rows, UIElement element)
	{
		var handle = TapHandles.For(element);
		rows.Append(TapRows.Candidate(handle, TapVisualTree.TypeNameOf(element), TapVisualTree.NameOf(element), AppMarkup.IsFrameworkType(element.GetType()))).Append('\n');
		return handle;
	}

	private bool Take(UIElement element, ulong handle, ulong preferred, string rows)
	{
		Watch(null);

		Has = true;
		Element = element;
		Handle = handle;
		PreferredHandle = preferred;
		Rows = rows;
		GoneReason = string.Empty;

		var drawn = Measure(out var rect);
		AnchorRect = drawn ? rect : Rect.Empty;
		_selectionRect = drawn ? WithBadge(rect) : Rect.Empty;
		ShowSelection();
		Watch(element);
		Reveal();

		OverlayState.Current.HasPick = true;
		Guard.Run("pick listeners", () => Changed?.Invoke());
		if (!drawn) TapLog.Write($"The picked {MarkWidgets.Describe(element)} could not be placed on the marks layer, so no mark is drawn.");
		return drawn;
	}

	// The pick's rectangle on the marks layer, or false where it has none there.
	private bool Measure(out Rect rect)
	{
		rect = Rect.Empty;
		return _overlay is not null && Element is { } element && _overlay.Marks.TryGetBounds(element, _overlay.TargetHandle, out rect);
	}

	private void ShowSelection()
	{
		if (_selectBox is null || _selectBadge is null) return;

		var bounds = Has && !AnchorRect.IsEmpty ? AnchorRect : (Rect?)null;
		MarkWidgets.Place(_selectBox, _selectBadge, bounds, Element is { } element ? MarkWidgets.Describe(element) : string.Empty);
		Lift();
	}

	// A selection made where the pointer already is snaps to full strength, as a click does; one made somewhere
	// else -- by handle, as an agent makes one -- fades up, and the next pointer move settles it.
	private void Reveal()
	{
		if (_fade is null || _overlay is null) return;

		var pointer = _overlay.Input.Locate(null).Dips;
		_overSelection = pointer is { } at && _selectionRect.Contains(at);
		if (_overSelection) _fade.Snap(SelectionNear);
		else _fade.To(SelectionNear);
	}

	private void PointerMoved(OverlayPointer pointer)
	{
		if (_fade is null || pointer.OverToolbar) return;

		var inside = Has && pointer.Dips is { } at && _selectionRect.Contains(at);
		if (inside == _overSelection) return;

		_overSelection = inside;
		_fade.To(inside ? SelectionNear : SelectionFar);
	}

	private void OverlayMoved()
	{
		Remeasure(force: true);
		if (_hovered is { } hovered) Hover(hovered);
	}

	private void Remeasure() => Remeasure(force: false);

	// Follows the picked element when the app lays out again: the mark is drawn at coordinates read out of the
	// app once, and an app that moves the element leaves it behind. LayoutUpdated fires for every pass on the
	// dispatcher, and redrawing the mark is itself a pass, so the comparison -- like with like, badge included
	// on both sides -- and the guard are what stop it scheduling itself for as long as the app stays up.
	private void Remeasure(bool force)
	{
		if (!Has || _updating) return;
		if (ClearIfGone()) return;

		var drawn = Measure(out var rect);
		var withBadge = drawn ? WithBadge(rect) : Rect.Empty;
		if (!force && withBadge == _selectionRect) return;

		_updating = true;
		try
		{
			AnchorRect = drawn ? rect : Rect.Empty;
			_selectionRect = withBadge;
			ShowSelection();
			Changed?.Invoke();
		}
		finally
		{
			_updating = false;
		}
	}

	private void Watch(UIElement? element)
	{
		if (_watched is { } watched)
		{
			watched.LayoutUpdated -= _layoutUpdated;
			if (watched is FrameworkElement framework) framework.Unloaded -= _unloaded;
		}

		_watched = null;
		if (element is null || _overlay is null || !element.CheckAccess()) return;

		_watched = element;
		element.LayoutUpdated += _layoutUpdated;
		if (element is FrameworkElement watchedFramework) watchedFramework.Unloaded += _unloaded;
	}

	// The element's rectangle grown upward to take in the badge above it: pointing at the caption is pointing at
	// the selection. A badge drawn inside the element because there was no room above is already covered.
	private static Rect WithBadge(Rect rect)
	{
		var reach = MarkWidgets.BadgeHeight + MarkWidgets.BadgeGap;
		var top = rect.Y - reach;
		return top < 0 ? rect : new Rect(rect.X, top, rect.Width, rect.Height + reach);
	}

	// An open popup is a topmost window, so a mark on an element inside one is drawn under it unless the marks
	// layer is lifted over it while that mark is up, and let down once no mark is on a popup. A popup opened
	// after the lift is raised over it again, so the layer is lifted afresh when the popup in question changes.
	private void Lift()
	{
		if (_overlay is null) return;

		var popup = PopupSource(_hoverBox?.Visibility == Visibility.Visible ? _hovered : null)
			?? PopupSource(Has && _selectBox?.Visibility == Visibility.Visible ? Element : null);
		if (ReferenceEquals(popup, _liftedOver)) return;

		_liftedOver = popup;
		_overlay.Marks.SetTopmost(false);
		if (popup is not null) _overlay.Marks.SetTopmost(true);
	}

	private static HwndSource? PopupSource(UIElement? element)
	{
		if (element is null || !element.CheckAccess()) return null;

		return TapHitTest.IsInPopup(element) ? PresentationSource.FromVisual(element) as HwndSource : null;
	}
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// What is under a point on the screen, topmost first, as the in-box tap's <c>Under</c> and <c>Beneath</c>
/// answer it: the open popups first, the most recently raised on top, then the window's content. Every pointer
/// mode resolves the pointer through here, so a pick, a hover and a ruler all mean the same element.
/// <para>
/// From the screen rather than from one window, because WPF gives every popup, menu and tooltip a window of
/// its own: a hit test of the target's content alone would look straight through an open menu and report the
/// page behind it, which is the wrong answer exactly where picking by clicking matters most. The windows are
/// taken in Windows' own z-order, and a window of the app that is not the target nor a popup over it, covering
/// the point, ends the search: what is under it is elsewhere, and the overlay covers one window.
/// </para>
/// <para>
/// By default only what WPF would route input to counts, which leaves out a hidden element, one with
/// <c>IsHitTestVisible = false</c> and a panel with no background: an empty panel stretched over
/// a window as a dialog host would otherwise sit over everything and every click would resolve to it. With
/// <c>all</c>, every visible element whose bounds hold the point counts, which is how an invisible host is
/// inspected on purpose. The tap's own windows are never hit. UI thread only, the overlay's.
/// </para>
/// </summary>
internal static class TapHitTest
{
	/// <summary>The most candidates a pick records: deep templates go on a long way, and the top of the stack is the useful part.</summary>
	public const int StackLimit = 16;

	private const uint NextWindow = 2;
	private const uint OwnerWindow = 4;

	/// <summary>
	/// Every element under <paramref name="screen"/> (device pixels), topmost first, each once: what the
	/// framework hit, each followed by the containers it sits in, before anything further back.
	/// </summary>
	public static List<UIElement> Under(TapOverlay overlay, Point screen, bool includeAll)
	{
		var found = new List<UIElement>();
		var seen = new HashSet<UIElement>();
		foreach (var source in WindowsUnder(overlay, screen))
		{
			if (source.RootVisual is not Visual root) continue;

			var point = root.PointFromScreen(screen);
			var stack = includeAll ? Geometric(root, point) : Framework(root, point);
			foreach (var element in stack)
			{
				if (seen.Add(element)) found.Add(element);
			}
		}

		return found;
	}

	/// <summary>
	/// The topmost element under <paramref name="screen"/> that the marks layer can place, with where it is on
	/// the layer, or null where there is none: an element with no size, or one said to be in another window, is
	/// not what was pointed at.
	/// </summary>
	public static UIElement? Beneath(TapOverlay overlay, Point screen, bool includeAll, out Rect bounds)
	{
		foreach (var element in Under(overlay, screen, includeAll))
		{
			if (overlay.Marks.TryGetBounds(element, overlay.TargetHandle, out bounds)) return element;
		}

		bounds = Rect.Empty;
		return null;
	}

	/// <summary>Whether <paramref name="element"/> is in an open popup, menu or tooltip rather than a window's content.</summary>
	public static bool IsInPopup(Visual element) =>
		PresentationSource.FromVisual(element)?.RootVisual?.GetType().Name == "PopupRoot";

	/// <summary>
	/// Whether <paramref name="source"/> is what the overlay covers: its target, or a popup opened from it, however
	/// many menus deep. Another window of the app is not, even one the target owns: a dialog is the app's to use.
	/// </summary>
	public static bool Covers(TapOverlay overlay, HwndSource source)
	{
		for (var current = source; current is not null; current = HwndSource.FromHwnd(GetWindow(current.Handle, OwnerWindow)))
		{
			if (current.Handle == overlay.TargetHandle) return true;
			if (current.RootVisual?.GetType().Name != "PopupRoot") return false;
		}

		return false;
	}

	// The app's windows on the overlay's thread that hold the point, topmost first, as far as the first one that
	// is neither the target nor a popup over it.
	private static IEnumerable<HwndSource> WindowsUnder(TapOverlay overlay, Point screen)
	{
		var holding = new Dictionary<nint, HwndSource>();
		foreach (var source in Sources())
		{
			if (source.IsDisposed || source.Dispatcher != overlay.Dispatcher || TapSurfaces.Owns(source)) continue;
			if (source.Handle == 0 || !Win32.IsWindowVisible(source.Handle)) continue;
			if (!GetWindowRect(source.Handle, out var rect)) continue;

			var holds = screen.X >= rect.Left && screen.X < rect.Right && screen.Y >= rect.Top && screen.Y < rect.Bottom;
			if (holds) holding[source.Handle] = source;
		}

		if (holding.Count == 0) yield break;

		for (var window = GetTopWindow(0); window != 0; window = GetWindow(window, NextWindow))
		{
			if (!holding.TryGetValue(window, out var source)) continue;

			var isTarget = window == overlay.TargetHandle;
			if (!Covers(overlay, source)) yield break;

			yield return source;
			if (isTarget) yield break;
		}
	}

	private static HwndSource[] Sources()
	{
		try
		{
			return [.. PresentationSource.CurrentSources.OfType<HwndSource>()];
		}
		catch (InvalidOperationException)
		{
			// The list changed while it was copied, as a window opened or closed; the next pointer move sees it settled.
			return [];
		}
	}

	// What the framework's own hit test finds, front to back, each hit widened to its containers. Containers
	// shared with a hit further back are held for that hit, so overlapping siblings come before the parent
	// they share rather than after the whole chain of the first.
	private static List<UIElement> Framework(Visual root, Point point)
	{
		var hits = new List<UIElement>();
		VisualTreeHelper.HitTest(
			root,
			// The hit test WPF routes input by passes over these two; the visual layer's own, which this is, does not.
			node => node is UIElement { IsVisible: false } or UIElement { IsHitTestVisible: false }
				? HitTestFilterBehavior.ContinueSkipSelfAndChildren
				: HitTestFilterBehavior.Continue,
			result =>
			{
				if (NearestElement(result.VisualHit) is { } element && !hits.Contains(element)) hits.Add(element);
				return HitTestResultBehavior.Continue;
			},
			new PointHitTestParameters(point));

		var chains = hits.Select(hit => Chain(hit, root)).ToList();
		var ordered = new List<UIElement>();
		for (var i = 0; i < chains.Count; i++)
		{
			foreach (var element in chains[i])
			{
				var heldForLater = false;
				for (var j = i + 1; j < chains.Count && !heldForLater; j++) heldForLater = chains[j].Contains(element);

				if (!heldForLater && !ordered.Contains(element)) ordered.Add(element);
			}
		}

		return ordered;
	}

	// Every visible element with a size whose bounds hold the point, front to back: children before their
	// parent, and a later sibling, which draws over an earlier one, before it.
	private static List<UIElement> Geometric(Visual root, Point point)
	{
		var found = new List<UIElement>();
		Collect(root, root, point, found);
		return found;
	}

	private static void Collect(DependencyObject node, Visual root, Point point, List<UIElement> found)
	{
		if (node is UIElement { IsVisible: false }) return;

		var count = node is Visual ? VisualTreeHelper.GetChildrenCount(node) : 0;
		for (var index = count - 1; index >= 0; index--)
		{
			if (VisualTreeHelper.GetChild(node, index) is { } child) Collect(child, root, point, found);
		}

		if (node is not UIElement element) return;
		if (element.RenderSize.Width <= 0 || element.RenderSize.Height <= 0) return;

		try
		{
			var bounds = element == root
				? new Rect(element.RenderSize)
				: element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
			if (bounds.Contains(point)) found.Add(element);
		}
		catch (InvalidOperationException)
		{
			// Not connected to this root after all, mid-removal: not under the point.
		}
	}

	private static UIElement? NearestElement(DependencyObject? node)
	{
		while (node is not null and not UIElement) node = VisualTreeHelper.GetParent(node);
		return node as UIElement;
	}

	// The element and every element it sits in, up to the root.
	private static List<UIElement> Chain(UIElement element, Visual root)
	{
		var chain = new List<UIElement>();
		DependencyObject? node = element;
		while (node is not null)
		{
			if (node is UIElement ui) chain.Add(ui);
			if (ReferenceEquals(node, root)) break;

			node = VisualTreeHelper.GetParent(node);
		}

		return chain;
	}

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GetWindowRect(nint window, out Win32.NativeRect rect);

	[DllImport("user32.dll")]
	private static extern nint GetTopWindow(nint window);

	[DllImport("user32.dll")]
	private static extern nint GetWindow(nint window, uint command);
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// Reads the app's visual tree into a <see cref="TapTree"/>, on demand, every time it is asked.
/// <para>
/// On demand rather than kept up to date, because WPF has no public stream of tree changes outside a debugger
/// it recognises: a tree read now is the tree now, and handles stay stable across reads through
/// <see cref="TapHandles"/>, so a host holding a handle from the last read still reaches the same element.
/// </para>
/// <para>
/// Every <see cref="PresentationSource"/> is a root: each top-level window, and each open popup, tooltip and
/// context menu, which WPF gives a window of its own. Each is read on its own dispatcher, because a WPF app can
/// run windows on more than one UI thread and an element answers only on the thread that made it. The tap's own
/// windows are never roots: the tree is the app's UI, not RoseMCP's.
/// </para>
/// </summary>
internal static class TapVisualTree
{
	private const uint OwnerWindow = 4;

	// How long a window on a UI thread other than the app's main one is waited for. Short, and then the window is left
	// out: a second thread that has stopped pumping would otherwise spend the whole request's bound, and no tree could be
	// read nor edit made in the window that is working.
	private static readonly TimeSpan SideThreadBound = TimeSpan.FromSeconds(2);

	private static T OnThreadOf<T>(Dispatcher dispatcher, Func<T> work) =>
		UiThread.Run(dispatcher, work, UiThread.Main is { } main && main != dispatcher ? SideThreadBound : null);

	private static bool IsSideThreadBusy(Exception exception, Dispatcher dispatcher) =>
		exception is UiThreadBusyException && UiThread.Main is { } main && main != dispatcher;

	/// <summary>
	/// A snapshot of every root's visual tree. Windows come in the order WPF registered them, which does not
	/// change as focus moves, so an unnamed root's address means the same window on every read; a popup comes
	/// straight after the window that owns it.
	/// </summary>
	public static TapTree Snapshot()
	{
		TapHandles.Sweep();

		var tree = new TapTree();
		var roots = Roots();
		for (var index = 0; index < roots.Count; index++)
		{
			var (source, root) = roots[index];
			foreach (var node in Read(source.Dispatcher, root, index)) tree.Add(node);
		}

		return tree;
	}

	// Every root the tap reports, in the order addresses count them: windows as WPF registered them, and the
	// popups each owns straight after it. Read on each source's own dispatcher, because a source answers its
	// root visual only there.
	private static List<(PresentationSource Source, Visual Root)> Roots()
	{
		var described = new List<RootInfo>();
		foreach (var source in Sources())
		{
			if (TapSurfaces.Owns(source)) continue;

			var info = Describe(source);
			if (info is not null) described.Add(info);
		}

		var ordered = new List<(PresentationSource, Visual)>();
		var placed = new HashSet<RootInfo>();
		foreach (var window in described.Where(info => !info.IsPopup))
		{
			ordered.Add((window.Source, window.Root));
			placed.Add(window);

			foreach (var popup in described.Where(info => info.IsPopup && info.Owner == window.Handle && info.Owner != 0))
			{
				ordered.Add((popup.Source, popup.Root));
				placed.Add(popup);
			}
		}

		// A popup whose owner is not one of the app's windows -- or is one of the tap's -- still belongs to the
		// app, so it is reported last rather than not at all.
		foreach (var orphan in described.Where(info => !placed.Contains(info)))
		{
			ordered.Add((orphan.Source, orphan.Root));
		}

		return ordered;
	}

	private static PresentationSource[] Sources()
	{
		try
		{
			return [.. PresentationSource.CurrentSources.OfType<PresentationSource>()];
		}
		catch (InvalidOperationException exception)
		{
			// The list changed while it was copied, as a window opened or closed. The next read sees it settled.
			TapLog.Write($"The app's windows changed while they were listed: {exception.Message}");
			return [];
		}
	}

	private static RootInfo? Describe(PresentationSource source)
	{
		try
		{
			return OnThreadOf(source.Dispatcher, () =>
			{
				if (source.IsDisposed || source.RootVisual is not { } root) return null;
				if (IsTapRoot(root)) return null;

				var handle = source is HwndSource hwnd ? hwnd.Handle : 0;
				var owner = handle != 0 ? GetWindow(handle, OwnerWindow) : 0;
				var isPopup = root.GetType().Name == "PopupRoot";

				// A chip's tooltip is a popup WPF made for the tap, so it is known by the window it opened from.
				if (isPopup && owner != 0 && TapSurfaces.Owns(HwndSource.FromHwnd(owner))) return null;

				return new RootInfo(source, root, handle, owner, isPopup);
			});
		}
		catch (Exception exception) when (IsSideThreadBusy(exception, source.Dispatcher))
		{
			TapLog.Write($"A window was left out of the tree: {exception.Message}.");
			return null;
		}
		catch (Exception exception) when (exception is InvalidOperationException or TaskCanceledException)
		{
			// The source's dispatcher has shut down: its thread is gone, and so is its window.
			return null;
		}
	}

	// The tap's own windows carry the overlay's name on their root as a second guard, for a window made before
	// it was recorded in TapSurfaces.
	private static bool IsTapRoot(Visual root) =>
		!TapTree.ShowOverlayInTree
			&& root is FrameworkElement { Name: TapSurfaces.OverlayName or TapSurfaces.TipName };

	private static List<TreeNode> Read(Dispatcher dispatcher, Visual root, int rootIndex)
	{
		try
		{
			return OnThreadOf(dispatcher, () =>
			{
				var nodes = new List<TreeNode>();
				Visit(root, parent: 0, rootIndex, nodes);
				return nodes;
			});
		}
		catch (Exception exception) when (exception is InvalidOperationException or TaskCanceledException || IsSideThreadBusy(exception, dispatcher))
		{
			TapLog.Write($"A root on another UI thread, busy or shut down, was skipped: {exception.Message}");
			return [];
		}
	}

	private static void Visit(DependencyObject element, ulong parent, int childIndex, List<TreeNode> nodes)
	{
		var handle = TapHandles.For(element);
		var (file, line, column) = TapSource.Of(element);
		nodes.Add(new TreeNode(handle, parent, childIndex, TypeNameOf(element), NameOf(element), file, line, column));

		// A hosted Win32 or Windows Forms window has no WPF tree beneath it, and anything that is not a visual
		// has no visual children to ask for.
		if (element is HwndHost) return;
		if (element is not (Visual or Visual3D)) return;

		var count = VisualTreeHelper.GetChildrenCount(element);
		for (var index = 0; index < count; index++)
		{
			if (VisualTreeHelper.GetChild(element, index) is { } child) Visit(child, handle, index, nodes);
		}
	}

	/// <summary>The full name of an element's type, as a tree row and a property reply report it.</summary>
	public static string TypeNameOf(object element) => element.GetType().FullName ?? element.GetType().Name;

	/// <summary>The element's name, or empty where it has none.</summary>
	public static string NameOf(DependencyObject element) => element switch
	{
		FrameworkElement framework => framework.Name ?? string.Empty,
		FrameworkContentElement content => content.Name ?? string.Empty,
		_ => string.Empty,
	};

	[DllImport("user32.dll")]
	private static extern nint GetWindow(nint window, uint command);

	private sealed record RootInfo(PresentationSource Source, Visual Root, nint Handle, nint Owner, bool IsPopup);
}

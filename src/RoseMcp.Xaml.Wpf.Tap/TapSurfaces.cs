using System.Windows;
using System.Windows.Interop;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// Every window the tap puts up in the app: the toolbar, the layers over the target, the tips. Kept in one
/// place for two reasons. None of them is ever the app's, so a tree read and a hit test skip whatever this
/// owns. And all of them close when this copy of the tap is stopped, because a window left behind would show
/// a second toolbar beside the one a replacement puts up and would hold the collectible context it was loaded
/// into alive for good.
/// </summary>
internal static class TapSurfaces
{
	/// <summary>The name every tap window's root carries, so the tap's own UI is recognisable even where this list is not consulted.</summary>
	public const string OverlayName = "__RoseMcpOverlay";

	/// <summary>The name every tip the tap shows carries.</summary>
	public const string TipName = "__RoseMcpOverlayTip";

	private static readonly object Gate = new();
	private static readonly List<HwndSource> Sources = [];

	/// <summary>Records a window the tap made. Called on the window's own thread, as it is made.</summary>
	public static void Add(HwndSource source)
	{
		lock (Gate) Sources.Add(source);
	}

	/// <summary>Forgets a window the tap closed itself.</summary>
	public static void Remove(HwndSource source)
	{
		lock (Gate) Sources.Remove(source);
	}

	/// <summary>Whether <paramref name="source"/> is one of the tap's own windows, which no reply reports.</summary>
	public static bool Owns(PresentationSource? source)
	{
		if (source is not HwndSource hwnd) return false;

		lock (Gate) return Sources.Contains(hwnd);
	}

	/// <summary>
	/// Closes every window the tap made, each on its own thread, without waiting for any of them: this runs on
	/// the endpoint's thread when the tap is stopped, and a busy UI thread must not wedge the endpoint.
	/// </summary>
	public static void CloseAll()
	{
		HwndSource[] closing;
		lock (Gate)
		{
			closing = [.. Sources];
			Sources.Clear();
		}

		foreach (var source in closing)
		{
			UiThread.Post(source.Dispatcher, () => Overlay.Guard.Run("closing a tap window", () =>
			{
				if (!source.IsDisposed) source.Dispose();
			}));
		}
	}
}

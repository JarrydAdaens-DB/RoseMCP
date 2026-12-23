using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The layer every tool draws on over the app: a window of its own, kept exactly over the target's client
/// area, that the pointer passes straight through.
/// <para>
/// A separate window rather than anything in the app's tree, because an adorner or a child in the app's
/// content is laid out, transformed, clipped and exposed to UI Automation as the app's own, and a tree read
/// would have to filter it out. Click-through at the Win32 level (<c>WS_EX_LAYERED | WS_EX_TRANSPARENT</c>),
/// so the app is untouched while nothing is armed; picking takes the app's input through the
/// <see cref="InputFilter"/> instead. It covers the same rectangle as the target, so under per-monitor DPI it
/// takes the target's scale and its DIPs are the target's client DIPs: a mark drawn at an element's position
/// lands on the element.
/// </para>
/// <para>
/// Three layers, bottom to top. <see cref="Wash"/>, the faint blue that says a pointer mode is armed.
/// <see cref="Marks"/>, a canvas for outlines, badges, rulers and change marks, which Magnify's transform
/// scales whole with the app, so every mark stays where its element went. <see cref="Lens"/>, a canvas that
/// is never transformed, for the pixel lens. Every element a tool puts here must be
/// <c>IsHitTestVisible = false</c>.
/// </para>
/// </summary>
internal sealed class MarksLayer
{
	private readonly Grid _root;
	private readonly nint _target;
	private bool _topmost;

	/// <summary>Builds the layer and its window over <paramref name="target"/>'s client area, hidden until it is first placed.</summary>
	public MarksLayer(nint target, Int32Rect client)
	{
		_target = target;
		Wash = OverlayWidgets.Plain(new Rectangle { Fill = OverlayLook.ArmedWash, Visibility = Visibility.Collapsed, IsHitTestVisible = false });
		Marks = OverlayWidgets.Plain(new Canvas { IsHitTestVisible = false });
		Lens = OverlayWidgets.Plain(new Canvas { IsHitTestVisible = false });

		_root = OverlayWidgets.Plain(new Grid { Name = TapSurfaces.OverlayName, IsHitTestVisible = false, UseLayoutRounding = true });
		System.Windows.Documents.TextElement.SetFontFamily(_root, OverlayLook.TextFont);
		TextOptions.SetTextFormattingMode(_root, TextFormattingMode.Display);
		_root.Children.Add(Wash);
		_root.Children.Add(Marks);
		_root.Children.Add(Lens);

		var parameters = new HwndSourceParameters(ToolbarWords.MarksTitle)
		{
			WindowStyle = Win32.WsPopup,
			ExtendedWindowStyle = Win32.WsExNoActivate | Win32.WsExToolWindow | Win32.WsExTransparent,
			UsesPerPixelTransparency = true,
			ParentWindow = target,
			PositionX = client.X,
			PositionY = client.Y,
			Width = Math.Max(1, client.Width),
			Height = Math.Max(1, client.Height),
		};

		Source = new HwndSource(parameters) { SizeToContent = SizeToContent.Manual };
		TapSurfaces.Add(Source);
		Source.RootVisual = _root;
	}

	/// <summary>The layer's window.</summary>
	public HwndSource Source { get; }

	/// <summary>The armed wash, filling the layer. <see cref="InputFilter.Arm"/> shows it unless told not to.</summary>
	public Rectangle Wash { get; }

	/// <summary>The canvas marks go on, positioned by <c>Canvas.Left</c>/<c>Canvas.Top</c> in the target's client DIPs, and scaled with the app by Magnify.</summary>
	public Canvas Marks { get; }

	/// <summary>The canvas above <see cref="Marks"/> that nothing transforms, for the pixel lens.</summary>
	public Canvas Lens { get; }

	/// <summary>
	/// A point on the screen, in device pixels, as DIPs on this layer, which are the target's client DIPs.
	/// Null while the layer is not on screen.
	/// </summary>
	public Point? FromScreen(Point screen)
	{
		if (Source.IsDisposed || Source.RootVisual is null) return null;

		return _root.PointFromScreen(screen);
	}

	/// <summary>
	/// Where <paramref name="element"/> is on this layer: its top-left corner and its render size mapped through
	/// the screen, so an element in an open popup or a scaled app is measured where it is drawn. False for an
	/// element with no size, one not on screen, or one in a window that belongs to another top-level window of
	/// the app, which is said to be elsewhere rather than drawn at coordinates in the wrong window. A rotated
	/// element gets its axis-aligned box.
	/// </summary>
	public bool TryGetBounds(UIElement element, nint target, out Rect bounds)
	{
		bounds = Rect.Empty;
		if (element.RenderSize.Width <= 0 || element.RenderSize.Height <= 0) return false;
		if (PresentationSource.FromVisual(element) is not HwndSource source || source.IsDisposed) return false;

		var sameWindow = Win32.GetAncestor(source.Handle, Win32.GaRootOwner) == Win32.GetAncestor(target, Win32.GaRootOwner);
		if (!sameWindow) return false;

		// All four corners, because two opposite ones of a square turned 45 degrees are straight above each other.
		var (width, height) = (element.RenderSize.Width, element.RenderSize.Height);
		foreach (var corner in new[] { new Point(0, 0), new Point(width, 0), new Point(0, height), new Point(width, height) })
		{
			if (FromScreen(element.PointToScreen(corner)) is not { } at) return false;

			bounds.Union(at);
		}

		return true;
	}

	/// <summary>
	/// Lifts the layer above topmost windows, or lets it down. An open WPF popup is a topmost window, so a mark
	/// on an element inside one is drawn under it unless the layer is lifted while that mark is up. The
	/// toolbar, owned by this layer, goes with it.
	/// </summary>
	public void SetTopmost(bool topmost)
	{
		if (_topmost == topmost || Source.IsDisposed) return;

		_topmost = topmost;

		// Never let down under an app that keeps itself on top: the layer belongs above its window. And the app's own
		// window is left where it is, or Windows takes it off the top together with a window it owns.
		var targetStaysOnTop = ((long)Win32.GetWindowLongPtr(_target, Win32.GwlExStyle) & Win32.WsExTopmost) != 0;
		if (!topmost && targetStaysOnTop) return;

		Win32.SetWindowPos(Source.Handle, topmost ? Win32.HwndTopmost : Win32.HwndNoTopmost, 0, 0, 0, 0, Win32.SwpNoMove | Win32.SwpNoSize | Win32.SwpNoActivate | Win32.SwpNoOwnerZOrder);
	}

	/// <summary>Moves the window over <paramref name="client"/>, in device pixels.</summary>
	public void Cover(Int32Rect client)
	{
		if (Source.IsDisposed) return;

		Win32.SetWindowPos(
			Source.Handle,
			0,
			client.X,
			client.Y,
			Math.Max(1, client.Width),
			Math.Max(1, client.Height),
			Win32.SwpNoZOrder | Win32.SwpNoActivate | Win32.SwpNoOwnerZOrder);
	}

	/// <summary>Shows the window without activating it, or hides it.</summary>
	public void Show(bool shown)
	{
		if (Source.IsDisposed) return;

		var visible = Win32.IsWindowVisible(Source.Handle);
		if (visible == shown) return;

		Win32.ShowWindow(Source.Handle, shown ? Win32.SwShowNoActivate : Win32.SwHide);
	}

	/// <summary>Closes the window. Safe to call more than once.</summary>
	public void Close()
	{
		TapSurfaces.Remove(Source);
		if (!Source.IsDisposed) Source.Dispose();
	}
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// Magnify: scaling the app with a render transform, or magnifying its pixels and reading the colour under the
/// pointer -- the in-box tap's <c>RoseZoomTool</c> (<c>tap_tool_zoom.h</c>).
/// <para>
/// Windows has a magnifier of its own, and it cannot do this one's job: it filters bilinearly and cannot be told
/// not to, so it can neither read an exact colour nor show a one-pixel gap at a corner radius.
/// </para>
/// <para>
/// Two kinds, because they answer different questions and neither substitutes for the other. Scale puts a
/// <see cref="ScaleTransform"/> on the app's own content: it stays live and sharp, text re-rendered at the new
/// size rather than resampled, so it is the one to read fine typography at; it is also a change to somebody
/// else's tree -- saved on the way in and restored exactly on the way out, but real while it is on. The pixel
/// lens leaves the app alone and magnifies a copy of its pixels, each one replicated into a square block, so what
/// is shown is the pixel grid the app produced; that is the one to answer "what colour is that, exactly" and "is
/// this edge one pixel or two" with, and why the colour readout lives with it.
/// </para>
/// <para>
/// The chip toggles between off and the lens; the row under the toolbar, shown only while Magnify is on, picks
/// the kind and the factor and carries the readout. The kind and the factor belong to the person, in
/// <see cref="OverlayState.Zoom"/> and here, and outlive a session; an overlay that goes takes the transform and
/// the lens down with it, and the next one puts them back.
/// </para>
/// </summary>
internal sealed class ZoomTool : OverlayTool
{
	/// <summary>
	/// The lens's size in device pixels, so it is a whole number of them at every factor: 192 divides by every
	/// power of two up to 32, which keeps each source pixel an exact square block.
	/// </summary>
	private const int LensDevicePixels = 192;

	private const int MinFactor = 2;
	private const int MaxFactor = 32;
	private const double LensGap = 18.0;

	/// <summary>
	/// Roughly twelve captures a second: fast enough to follow an animating app, slow enough that a capture is a
	/// fraction of a frame. A rate, not a queue: a tick that finds one under way is skipped.
	/// </summary>
	private static readonly TimeSpan LensInterval = TimeSpan.FromMilliseconds(80);

	private static readonly SolidColorBrush Outside = OverlayLook.Brush(0xFF, 0x1C, 0x1C, 0x22);
	private static readonly SolidColorBrush SwatchEdge = OverlayLook.Brush(0xFF, 0x53, 0x53, 0x63);

	private static int _factor = 4;
	private static string _colourHex = string.Empty;
	private static Point _colourAt = new(-1, -1);

	private readonly List<SavedTransform> _saved = [];
	private TapOverlay? _overlay;
	private Action? _redraw;
	private Action<OverlayPointer>? _moved;
	private Action? _left;
	private Action? _followed;
	private StackPanel? _row;
	private ToolbarChip? _scaleChip;
	private ToolbarChip? _pixelChip;
	private ToolbarChip? _outChip;
	private ToolbarChip? _inChip;
	private TextBlock? _factorLabel;
	private Rectangle? _swatch;
	private TextBlock? _hexLabel;
	private Border? _lens;
	private Image? _lensImage;
	private Rectangle? _pixelBox;
	private WriteableBitmap? _lensBitmap;
	private DispatcherTimer? _lensTimer;
	private ScreenPixels? _screen;
	private byte[] _source = [];
	private byte[] _frame = [];
	private int _sourceSize;
	private int _sourceLeft;
	private int _sourceTop;
	private bool _capturing;
	private bool _transformed;
	private ZoomKind _shown = ZoomKind.Off;
	private Point _lensAt = new(-1, -1);

	/// <summary>The factor both kinds magnify by: 2, 4, 8, 16 or 32.</summary>
	public static int Factor => _factor;

	public override IEnumerable<KeyValuePair<ToolbarChipKind, ChipTool>> Chips =>
	[
		new(ToolbarChipKind.Magnify, new ChipTool { Clicked = () => Current?.Toggle() }),
	];

	/// <summary>The tool attached to the overlay that is up, or null.</summary>
	private static ZoomTool? Current { get; set; }

	/// <summary>
	/// The colour the lens is reading, as <c>#RRGGBB</c>, and where in the app it read it, in the target's client
	/// DIPs. False with the lens off, and before it has read anything: what Ask sends as "the lens colour" has to
	/// be a colour somebody could see in the readout, never a guess at one. UI thread only, the overlay's.
	/// </summary>
	public static bool Colour(out string hex, out Point at)
	{
		hex = _colourHex;
		at = _colourAt;
		return OverlayState.Current.Zoom == ZoomKind.Lens && hex.Length > 0;
	}

	public override void Attach(TapOverlay overlay)
	{
		_overlay = overlay;
		Current = this;

		BuildRow(overlay);
		BuildLens(overlay);

		_redraw = () => Guard.Run("zoom redraw", Redraw);
		_moved = pointer => Guard.Run("zoom pointer", () => PointerMoved(pointer));
		_left = () => Guard.Run("zoom pointer leaving", () => PointerMoved(null));
		_followed = () => Guard.Run("zoom following the window", Followed);

		overlay.State.Changed += _redraw;
		overlay.Input.PointerMoved += _moved;
		overlay.Input.PointerLeft += _left;
		overlay.Moved += _followed;

		Redraw();
	}

	public override void Detach(TapOverlay overlay)
	{
		if (!ReferenceEquals(_overlay, overlay)) return;

		overlay.State.Changed -= _redraw;
		overlay.Input.PointerMoved -= _moved;
		overlay.Input.PointerLeft -= _left;
		overlay.Moved -= _followed;

		Leave(_shown);
		_shown = ZoomKind.Off;
		_screen?.Dispose();
		_screen = null;
		_lensBitmap = null;

		if (ReferenceEquals(Current, this)) Current = null;
		_overlay = null;
	}

	private void Toggle() => SetKind(OverlayState.Current.Zoom == ZoomKind.Off ? ZoomKind.Lens : ZoomKind.Off);

	/// <summary>Switches to <paramref name="kind"/>. The state is set and every chip redraws from it; <see cref="Redraw"/> does the switching.</summary>
	private void SetKind(ZoomKind kind)
	{
		if (OverlayState.Current.Zoom == kind) return;

		OverlayState.Current.Zoom = kind;
		TapLog.Write($"Zoom {kind.ToString().ToLowerInvariant()} at {_factor}x.");
	}

	/// <summary>
	/// Brings what is on screen into line with the state: leaves the kind that was shown and enters the one the
	/// state names, then lights the row's own chips. Leaving the scale has to put the app back before anything
	/// else; leaving the lens has to stop its timer, or captures keep running over an app nobody is inspecting.
	/// </summary>
	private void Redraw()
	{
		if (_overlay is null) return;

		var wanted = OverlayState.Current.Zoom;
		if (wanted != _shown)
		{
			Leave(_shown);
			_shown = wanted;
			Enter(_shown);
			if (_row is not null) _row.Visibility = wanted == ZoomKind.Off ? Visibility.Collapsed : Visibility.Visible;
		}

		if (_scaleChip is null || _pixelChip is null || _inChip is null || _outChip is null) return;

		_scaleChip.Lit = wanted == ZoomKind.Transform;
		_pixelChip.Lit = wanted == ZoomKind.Lens;

		// The ends of the range are said by disabling rather than by doing nothing, which reads as broken.
		_inChip.Enabled = _factor < MaxFactor;
		_outChip.Enabled = _factor > MinFactor;
	}

	private void Enter(ZoomKind kind)
	{
		if (kind == ZoomKind.Transform) ApplyTransform();
		if (kind == ZoomKind.Lens) StartLens();
	}

	private void Leave(ZoomKind kind)
	{
		if (kind == ZoomKind.Transform) ClearTransform();
		if (kind == ZoomKind.Lens) StopLens();
	}

	/// <summary>
	/// Powers of two, because at a whole factor every source pixel becomes an exact square block; a fractional
	/// one puts some pixels in a 3-wide column and the next in a 4-wide one, which reads as the app having uneven
	/// strokes it does not have.
	/// </summary>
	private void ZoomBy(int step)
	{
		var previous = _factor;
		if (step > 0 && _factor < MaxFactor) _factor *= 2;
		if (step < 0 && _factor > MinFactor) _factor /= 2;
		if (_factor == previous) return;

		if (_factorLabel is not null) _factorLabel.Text = FactorText();
		if (_shown == ZoomKind.Transform) ApplyTransform();
		if (_shown == ZoomKind.Lens) Capture();
		Redraw();
	}

	private static string FactorText() => _factor.ToString(CultureInfo.InvariantCulture) + "x";

	/// <summary>
	/// Where the lens reads and the scale grows about: the pointer, taken only from moves that are not over the
	/// toolbar, so the lens and its colour stay put while a chip -- Ask -- is reached for. A pointer that leaves
	/// the app is unknown, which hides the lens and leaves the scale where it is.
	/// </summary>
	private void PointerMoved(OverlayPointer? pointer)
	{
		if (pointer is { OverToolbar: true }) return;

		_lensAt = pointer?.Dips ?? new Point(-1, -1);
		if (_shown == ZoomKind.Lens) DrawLens();
		if (_shown == ZoomKind.Transform) UpdateOrigin();
	}

	private void Followed()
	{
		if (_shown == ZoomKind.Lens) Capture();
	}

	private bool PointerInside()
	{
		if (_overlay is null) return false;

		var extent = _overlay.Extent;
		return _lensAt.X >= 0 && _lensAt.Y >= 0 && _lensAt.X < extent.Width && _lensAt.Y < extent.Height;
	}

	// ---- Scale ----

	/// <summary>
	/// What the scale applies to: the window's content, rather than the window, which WPF does not let be
	/// transformed. A root that is not a window is scaled itself.
	/// </summary>
	private UIElement? ScaleTarget()
	{
		var root = _overlay?.Target.RootVisual;
		return root switch
		{
			Window { Content: UIElement content } => content,
			Window window when VisualTreeHelper.GetChildrenCount(window) > 0 => VisualTreeHelper.GetChild(window, 0) as UIElement,
			Window => null,
			UIElement element => element,
			_ => null,
		};
	}

	private void ApplyTransform()
	{
		if (ScaleTarget() is not { } target)
		{
			TapLog.Write("Zoom found no app content to scale.");
			return;
		}

		// Saved on the way in and restored on the way out, rather than cleared: an app is free to have a transform
		// of its own, and clearing it on exit would be a change nobody asked for. The local value is what is saved,
		// so a transform the app's style sets comes back by the style rather than as a copy.
		if (!_transformed)
		{
			_saved.Add(new SavedTransform(target, target.ReadLocalValue(UIElement.RenderTransformProperty), target.ReadLocalValue(UIElement.RenderTransformOriginProperty)));
			_transformed = true;
		}

		target.RenderTransform = new ScaleTransform(_factor, _factor);
		UpdateOrigin();
		Remeasure(target);
	}

	/// <summary>
	/// Keeps the point under the pointer where it is, which is what makes the scaled app navigable: a render
	/// transform grows its element about its origin, so with the origin under the pointer, moving the pointer
	/// pans rather than flings. An unknown pointer leaves the origin alone rather than resolving to a corner, or
	/// the app scales about its top-left and at 4x every part of it is off screen.
	/// </summary>
	private void UpdateOrigin()
	{
		if (!_transformed || !PointerInside() || _overlay is null) return;

		var extent = _overlay.Extent;
		foreach (var saved in _saved)
		{
			var width = saved.Element is FrameworkElement { ActualWidth: > 0 } sized ? sized.ActualWidth : extent.Width;
			var height = saved.Element is FrameworkElement { ActualHeight: > 0 } tall ? tall.ActualHeight : extent.Height;
			var x = width > 0 ? Math.Clamp(_lensAt.X / width, 0.0, 1.0) : 0.5;
			var y = height > 0 ? Math.Clamp(_lensAt.Y / height, 0.0, 1.0) : 0.5;
			saved.Element.RenderTransformOrigin = new Point(x, y);
			Remeasure(saved.Element);
		}
	}

	private void ClearTransform()
	{
		if (!_transformed) return;

		_transformed = false;
		foreach (var saved in _saved)
		{
			Restore(saved.Element, UIElement.RenderTransformProperty, saved.Transform);
			Restore(saved.Element, UIElement.RenderTransformOriginProperty, saved.Origin);
			Remeasure(saved.Element);
		}

		_saved.Clear();
	}

	private static void Restore(UIElement element, DependencyProperty property, object local)
	{
		if (local == DependencyProperty.UnsetValue) element.ClearValue(property);
		else element.SetValue(property, local);
	}

	/// <summary>
	/// Has every mark measured again. A mark is placed from where its element is drawn on the screen, so it
	/// follows the scale without being scaled itself -- but a render transform is not layout, and nothing
	/// re-measures on its own. Arranging the scaled element again is a layout pass, which every mark already
	/// listens for, and costs little: its children keep their places.
	/// </summary>
	private static void Remeasure(UIElement element) => element.InvalidateArrange();

	// ---- Pixel lens ----

	private void StartLens()
	{
		if (_overlay is null) return;

		_screen ??= new ScreenPixels();
		_screen.Start([_overlay.Marks.Source.Handle, _overlay.Toolbar.Source.Handle]);

		_lensTimer ??= new DispatcherTimer(LensInterval, DispatcherPriority.Background, (_, _) => Guard.Run("lens capture", Capture), _overlay.Dispatcher);
		_lensTimer.Start();
		Capture();
	}

	/// <summary>
	/// Stops the captures and drops the last one. A stale frame is worse than none: it would answer the next
	/// question about a window that has since moved on, and answer it confidently.
	/// </summary>
	private void StopLens()
	{
		_lensTimer?.Stop();
		_screen?.Stop();
		_source = [];
		_sourceSize = 0;

		if (_lens is not null) _lens.Visibility = Visibility.Collapsed;
		if (_hexLabel is not null) _hexLabel.Text = "--";
		if (_swatch is not null) _swatch.Fill = OverlayLook.Clear;
		_colourHex = string.Empty;
		_colourAt = new Point(-1, -1);
	}

	/// <summary>
	/// One read of the pixels around the pointer, on the timer, never two at once. Only the square the lens shows
	/// is read, so a frame is a few thousand pixels however big the window.
	/// </summary>
	private void Capture()
	{
		if (_overlay is null || _screen is null || _shown != ZoomKind.Lens || _capturing) return;

		if (!PointerInside())
		{
			if (_lens is not null) _lens.Visibility = Visibility.Collapsed;
			return;
		}

		_capturing = true;
		try
		{
			var span = LensDevicePixels / _factor;
			var centre = _overlay.ClientToScreen(_lensAt);
			var left = (int)Math.Floor(centre.X) - (span / 2);
			var top = (int)Math.Floor(centre.Y) - (span / 2);

			if (_source.Length != span * span * 4) _source = new byte[span * span * 4];

			var clientOrigin = _overlay.ClientToScreen(new Point(0, 0));
			if (!_screen.Read(left, top, span, _source, _overlay.Target.RootVisual, clientOrigin, _overlay.Scale))
			{
				_sourceSize = 0;
				return;
			}

			_sourceSize = span;
			_sourceLeft = left;
			_sourceTop = top;
			DrawLens();
		}
		finally
		{
			_capturing = false;
		}
	}

	/// <summary>
	/// Draws the lens from the last read, and reads the colour under the pointer from the same pixels. The two are
	/// one operation on purpose: the hex is the middle pixel of what the lens shows, so they cannot disagree.
	/// </summary>
	private void DrawLens()
	{
		if (_overlay is null || _lens is null || _lensImage is null || _pixelBox is null) return;
		if (_shown != ZoomKind.Lens || _sourceSize <= 0) return;

		if (!PointerInside())
		{
			_lens.Visibility = Visibility.Collapsed;
			return;
		}

		var scale = _overlay.Scale;
		var span = _sourceSize;
		var block = LensDevicePixels / span;

		// Outside the window is drawn as the panel's own dark, so the lens says where the window ends rather than
		// repeating what is beside it.
		var clientOrigin = _overlay.ClientToScreen(new Point(0, 0));
		var extent = _overlay.Extent;
		var clientLeft = (int)Math.Round(clientOrigin.X);
		var clientTop = (int)Math.Round(clientOrigin.Y);
		var clientRight = clientLeft + (int)Math.Round(extent.Width * scale.X);
		var clientBottom = clientTop + (int)Math.Round(extent.Height * scale.Y);

		if (_frame.Length != LensDevicePixels * LensDevicePixels * 4) _frame = new byte[LensDevicePixels * LensDevicePixels * 4];

		// The replication, which is the whole of nearest neighbour: every lens pixel takes the source pixel it
		// lands on, with no blending, so a one-pixel line stays one block wide and a boundary stays a boundary.
		for (var y = 0; y < LensDevicePixels; y++)
		{
			var sourceY = y / block;
			var screenY = _sourceTop + sourceY;
			for (var x = 0; x < LensDevicePixels; x++)
			{
				var sourceX = x / block;
				var screenX = _sourceLeft + sourceX;
				var to = ((y * LensDevicePixels) + x) * 4;
				var outside = screenX < clientLeft || screenY < clientTop || screenX >= clientRight || screenY >= clientBottom;
				if (outside)
				{
					_frame[to] = 0x22;
					_frame[to + 1] = 0x1C;
					_frame[to + 2] = 0x1C;
					_frame[to + 3] = 0xFF;
					continue;
				}

				var from = ((sourceY * span) + sourceX) * 4;
				_frame[to] = _source[from];
				_frame[to + 1] = _source[from + 1];
				_frame[to + 2] = _source[from + 2];
				_frame[to + 3] = _source[from + 3];
			}
		}

		var dpiX = 96.0 * scale.X;
		var dpiY = 96.0 * scale.Y;
		var reuse = _lensBitmap is not null && Math.Abs(_lensBitmap.DpiX - dpiX) < 0.01 && Math.Abs(_lensBitmap.DpiY - dpiY) < 0.01;
		if (!reuse)
		{
			_lensBitmap = new WriteableBitmap(LensDevicePixels, LensDevicePixels, dpiX, dpiY, PixelFormats.Bgra32, null);
			_lensImage.Source = _lensBitmap;
		}

		_lensBitmap!.WritePixels(new Int32Rect(0, 0, LensDevicePixels, LensDevicePixels), _frame, LensDevicePixels * 4, 0);

		// Sized so one bitmap pixel lands on one device pixel; left to layout it would be scaled and resampled,
		// the filtering this whole path exists to avoid.
		var width = LensDevicePixels / scale.X;
		var height = LensDevicePixels / scale.Y;
		_lensImage.Width = width;
		_lensImage.Height = height;

		// The pixel the hex quotes, outlined: span/2 blocks in, each block a factor of device pixels wide.
		_pixelBox.Width = block / scale.X;
		_pixelBox.Height = block / scale.Y;
		_pixelBox.Margin = new Thickness((span / 2) * block / scale.X, (span / 2) * block / scale.Y, 0, 0);

		PlaceLens(width, height, extent);
		ShowColour(span / 2, span / 2, span, outsideCentre: IsOutside(_sourceLeft + (span / 2), _sourceTop + (span / 2), clientLeft, clientTop, clientRight, clientBottom));
		_lens.Visibility = Visibility.Visible;
	}

	private static bool IsOutside(int x, int y, int left, int top, int right, int bottom) => x < left || y < top || x >= right || y >= bottom;

	/// <summary>Beside the pointer, flipped to whichever side has room and kept inside the window, so the lens never sits under the pointer it follows.</summary>
	private void PlaceLens(double width, double height, Size extent)
	{
		if (_lens is null) return;

		var left = _lensAt.X + LensGap;
		if (left + width > extent.Width) left = _lensAt.X - LensGap - width;

		var top = _lensAt.Y + LensGap;
		if (top + height > extent.Height) top = _lensAt.Y - LensGap - height;

		Canvas.SetLeft(_lens, Math.Clamp(left, 0.0, Math.Max(0.0, extent.Width - width)));
		Canvas.SetTop(_lens, Math.Clamp(top, 0.0, Math.Max(0.0, extent.Height - height)));
	}

	/// <summary>
	/// The colour under the pointer as a swatch and as hex. BGRA is the order the pixels come in, which is not the
	/// order a colour is written in: backwards gives a plausible colour with red and blue swapped. The alpha is
	/// said only when it is not the obvious answer.
	/// </summary>
	private void ShowColour(int x, int y, int span, bool outsideCentre)
	{
		if (_hexLabel is null || _swatch is null) return;

		if (outsideCentre)
		{
			_hexLabel.Text = "--";
			_colourHex = string.Empty;
			return;
		}

		var at = ((y * span) + x) * 4;
		var blue = _source[at];
		var green = _source[at + 1];
		var red = _source[at + 2];
		var alpha = _source[at + 3];

		var hex = string.Create(CultureInfo.InvariantCulture, $"#{red:X2}{green:X2}{blue:X2}");
		_hexLabel.Text = alpha == 0xFF ? hex : string.Create(CultureInfo.InvariantCulture, $"{hex} a{alpha}");
		_swatch.Fill = OverlayLook.Brush(0xFF, red, green, blue);

		// Kept beside the readout, from the same pixel, so what Ask sends is the colour on screen.
		_colourHex = hex;
		_colourAt = _lensAt;
	}

	// ---- Building ----

	/// <summary>The row under the toolbar: Scale, Pixel lens, Zoom out, Zoom in, the factor, the swatch and the hex. Hidden until Magnify is on.</summary>
	private void BuildRow(TapOverlay overlay)
	{
		_scaleChip = RowChip(OverlayWidgets.IconScale, "Scale the app itself -- a render transform on the live content, so text and vectors stay sharp", () => SetKind(ZoomKind.Transform));
		_pixelChip = RowChip(OverlayWidgets.IconPixels, "Pixel lens -- exact pixels and exact colours, which the Windows magnifier smooths; the app is left alone", () => SetKind(ZoomKind.Lens));
		_outChip = RowChip(OverlayWidgets.IconZoomOut, "Zoom out", () => ZoomBy(-1));
		_inChip = RowChip(OverlayWidgets.IconZoomIn, "Zoom in", () => ZoomBy(1));

		_factorLabel = OverlayWidgets.Label(FactorText(), 11, 0xC8);
		_factorLabel.MinWidth = 26;
		_factorLabel.TextAlignment = TextAlignment.Center;

		// The swatch matters as much as the digits: six hex characters are hard to tell apart at a glance and a
		// filled square is not.
		_swatch = OverlayWidgets.Plain(new Rectangle
		{
			Width = 12,
			Height = 12,
			RadiusX = 2,
			RadiusY = 2,
			Stroke = SwatchEdge,
			StrokeThickness = 1,
			Fill = OverlayLook.Clear,
			VerticalAlignment = VerticalAlignment.Center,
		});

		// Monospaced, because a proportional hex changes width as the pointer moves and the row jitters under it.
		_hexLabel = OverlayWidgets.Label("--", 11, 0xE8, new FontFamily("Consolas"));
		_hexLabel.MinWidth = 64;

		_row = OverlayWidgets.Plain(new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Margin = new Thickness(4, 0, 4, 3),
			HorizontalAlignment = HorizontalAlignment.Left,
			Visibility = Visibility.Collapsed,
		});

		UIElement[] items = [_scaleChip.Button, _pixelChip.Button, _outChip.Button, _inChip.Button, _factorLabel, _swatch, _hexLabel];
		foreach (var item in items)
		{
			// The native row's 4-DIP spacing, which a WPF StackPanel does not have.
			if (_row.Children.Count > 0 && item is FrameworkElement spaced) spaced.Margin = new Thickness(4, 0, 0, 0);
			_row.Children.Add(item);
		}

		overlay.Toolbar.AddRow(_row);
	}

	private static ToolbarChip RowChip(char glyph, string tip, Action clicked)
	{
		var chip = new ToolbarChip(OverlayWidgets.Glyph(glyph, 12), tip);
		chip.Clicked += () => Guard.Run(tip, clicked);
		return chip;
	}

	/// <summary>
	/// The lens: an accent-edged square on the layer nothing transforms, the magnified pixels in it and an outline
	/// on the one pixel the readout quotes, without which "which of these blocks is under the pointer" is a guess
	/// that is wrong as often as not at 4x. Never takes the pointer, or what it magnifies stops receiving it.
	/// </summary>
	private void BuildLens(TapOverlay overlay)
	{
		_lensImage = OverlayWidgets.Plain(new Image
		{
			Stretch = Stretch.Fill,
			SnapsToDevicePixels = true,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
		});
		RenderOptions.SetBitmapScalingMode(_lensImage, BitmapScalingMode.NearestNeighbor);

		_pixelBox = OverlayWidgets.Plain(new Rectangle
		{
			Stroke = OverlayLook.Accent,
			StrokeThickness = 1,
			Fill = OverlayLook.Clear,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
			IsHitTestVisible = false,
		});

		var stack = OverlayWidgets.Plain(new Grid { IsHitTestVisible = false });
		stack.Children.Add(_lensImage);
		stack.Children.Add(_pixelBox);

		_lens = OverlayWidgets.Plain(new Border
		{
			BorderBrush = OverlayLook.Accent,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(2),
			Background = Outside,
			Visibility = Visibility.Collapsed,
			IsHitTestVisible = false,
			SnapsToDevicePixels = true,
			Child = stack,
		});

		overlay.Marks.Lens.Children.Add(_lens);
	}

	/// <summary>What an element had before the scale replaced it: its own local values, or unset where it had none.</summary>
	private sealed record SavedTransform(UIElement Element, object Transform, object Origin);
}

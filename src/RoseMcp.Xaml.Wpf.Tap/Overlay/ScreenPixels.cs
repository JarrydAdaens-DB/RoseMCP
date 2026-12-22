using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// Reads a small square of what is on the screen, as BGRA bytes in device pixels, for the pixel lens: a copy of
/// the screen itself, with the tap's own windows left out of it by <c>WDA_EXCLUDEFROMCAPTURE</c>, or, where
/// Windows refuses that, a render of the app's own content.
/// <para>
/// The screen copy is preferred because it reads what is actually on screen -- open popups, hosted Win32
/// content such as a WebView2 or a WinForms host, and the pixels the GPU produced -- at the cost of a few
/// hundred bytes a frame. The render is what the in-box tap does (a <c>RenderTargetBitmap</c> of the content),
/// which leaves the overlay out by construction, and is kept for a Windows older than 10 2004, where the
/// exclusion does not exist: there the screen copy would put the lens inside its own picture.
/// </para>
/// <para>
/// UI thread only, the overlay's. Not thread-safe; one per lens.
/// </para>
/// </summary>
internal sealed class ScreenPixels : IDisposable
{
	private const uint WdaNone = 0x00;
	private const uint WdaExcludeFromCapture = 0x11;
	private const int SrcCopy = 0x00CC0020;

	private readonly List<nint> _excluded = [];
	private nint _memoryDc;
	private nint _bitmap;
	private nint _bits;
	private nint _previous;
	private int _size;

	/// <summary>Whether frames come from the screen, which needs the tap's windows left out; false reads the app's content instead.</summary>
	public bool FromScreen { get; private set; }

	/// <summary>
	/// Leaves <paramref name="windows"/> out of every screen capture -- this one, and any other made while the lens
	/// is on -- and reads frames from the screen; or, where Windows refuses for any of them, puts every one back
	/// and reads frames from the app's content.
	/// </summary>
	public void Start(IEnumerable<nint> windows)
	{
		Stop();

		var refused = false;
		foreach (var window in windows)
		{
			if (window == 0) continue;
			if (!SetWindowDisplayAffinity(window, WdaExcludeFromCapture))
			{
				refused = true;
				TapLog.Write($"Windows would not leave window 0x{window:X} out of screen captures (error {Marshal.GetLastWin32Error()}), so the lens reads the app's content instead of the screen.");
				break;
			}

			_excluded.Add(window);
		}

		if (refused) Release();

		FromScreen = !refused;
	}

	/// <summary>Puts the tap's windows back in screen captures and frees the capture buffer. Safe to call more than once.</summary>
	public void Stop()
	{
		Release();
		FreeBitmap();
		FromScreen = false;
	}

	public void Dispose() => Stop();

	/// <summary>
	/// The <paramref name="size"/>-pixel square whose top-left device pixel on the screen is
	/// <paramref name="screenX"/>,<paramref name="screenY"/>, as BGRA rows top to bottom, into
	/// <paramref name="pixels"/>. From the screen when <see cref="FromScreen"/>, every pixel opaque, because what
	/// is on a screen has no transparency; else rendered from <paramref name="root"/>, the target's root visual,
	/// whose top-left is the screen point <paramref name="clientOrigin"/> at <paramref name="scale"/> device pixels
	/// per DIP. False where nothing could be read.
	/// </summary>
	public bool Read(int screenX, int screenY, int size, byte[] pixels, Visual? root, Point clientOrigin, Vector scale)
	{
		return FromScreen ? CopyScreen(screenX, screenY, size, pixels) : Render(screenX, screenY, size, pixels, root, clientOrigin, scale);
	}

	private bool CopyScreen(int x, int y, int size, byte[] pixels)
	{
		if (!EnsureBitmap(size)) return false;

		var screen = GetDC(0);
		if (screen == 0) return false;

		try
		{
			// SRCCOPY alone. The screen DC reads the desktop DWM composed, layered windows included -- the app's own
			// transparent popups are layered, by SetLayeredWindowAttributes or per pixel -- so CAPTUREBLT adds nothing
			// here, and it is the flag reported to hide and re-show the cursor on every copy, which at the lens's rate is a
			// flicker under the very pointer the lens follows. This path exists only on a Windows with capture
			// exclusion, where composition is always on.
			if (!BitBlt(_memoryDc, 0, 0, size, size, screen, x, y, SrcCopy)) return false;
		}
		finally
		{
			_ = ReleaseDC(0, screen);
		}

		_ = GdiFlush();
		Marshal.Copy(_bits, pixels, 0, size * size * 4);

		// A copy into a 32-bit DIB leaves the fourth byte zero.
		for (var alpha = 3; alpha < size * size * 4; alpha += 4) pixels[alpha] = 0xFF;

		return true;
	}

	/// <summary>
	/// Renders the square from the app's content rather than the screen: a brush over the root visual, looking at
	/// just the square, drawn into a bitmap the square's size. Costs a walk of the visual tree but a render of a
	/// few thousand pixels, not of the window.
	/// </summary>
	private static bool Render(int x, int y, int size, byte[] pixels, Visual? root, Point clientOrigin, Vector scale)
	{
		if (root is null) return false;

		var view = new Rect((x - clientOrigin.X) / scale.X, (y - clientOrigin.Y) / scale.Y, size / scale.X, size / scale.Y);
		var brush = new VisualBrush(root)
		{
			Viewbox = view,
			ViewboxUnits = BrushMappingMode.Absolute,
			Stretch = Stretch.Fill,
		};

		var drawing = new DrawingVisual();
		using (var context = drawing.RenderOpen()) context.DrawRectangle(brush, null, new Rect(0, 0, size, size));

		var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
		bitmap.Render(drawing);
		bitmap.CopyPixels(pixels, size * 4, 0);
		return true;
	}

	private bool EnsureBitmap(int size)
	{
		if (_bitmap != 0 && _size == size) return true;

		FreeBitmap();

		var screen = GetDC(0);
		if (screen == 0) return false;

		try
		{
			_memoryDc = CreateCompatibleDC(screen);
			var header = new BitmapInfoHeader
			{
				Size = Marshal.SizeOf<BitmapInfoHeader>(),
				Width = size,

				// Negative for rows top to bottom, the order the lens reads them in.
				Height = -size,
				Planes = 1,
				BitCount = 32,
			};

			_bitmap = CreateDIBSection(screen, ref header, 0, out _bits, 0, 0);
			if (_memoryDc == 0 || _bitmap == 0 || _bits == 0)
			{
				FreeBitmap();
				return false;
			}

			_previous = SelectObject(_memoryDc, _bitmap);
			_size = size;
			return true;
		}
		finally
		{
			_ = ReleaseDC(0, screen);
		}
	}

	private void FreeBitmap()
	{
		if (_memoryDc != 0 && _previous != 0) SelectObject(_memoryDc, _previous);
		if (_bitmap != 0) DeleteObject(_bitmap);
		if (_memoryDc != 0) DeleteDC(_memoryDc);

		_memoryDc = 0;
		_bitmap = 0;
		_bits = 0;
		_previous = 0;
		_size = 0;
	}

	private void Release()
	{
		foreach (var window in _excluded)
		{
			// A window already destroyed has nothing left to put back.
			if (HwndSource.FromHwnd(window) is { IsDisposed: false }) SetWindowDisplayAffinity(window, WdaNone);
		}

		_excluded.Clear();
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct BitmapInfoHeader
	{
		public int Size;
		public int Width;
		public int Height;
		public short Planes;
		public short BitCount;
		public int Compression;
		public int SizeImage;
		public int XPelsPerMeter;
		public int YPelsPerMeter;
		public int ClrUsed;
		public int ClrImportant;
	}

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

	[DllImport("user32.dll")]
	private static extern nint GetDC(nint window);

	[DllImport("user32.dll")]
	private static extern int ReleaseDC(nint window, nint dc);

	[DllImport("gdi32.dll")]
	private static extern nint CreateCompatibleDC(nint dc);

	[DllImport("gdi32.dll")]
	private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader header, uint usage, out nint bits, nint section, uint offset);

	[DllImport("gdi32.dll")]
	private static extern nint SelectObject(nint dc, nint gdiObject);

	[DllImport("gdi32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool DeleteObject(nint gdiObject);

	[DllImport("gdi32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool DeleteDC(nint dc);

	[DllImport("gdi32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int operation);

	[DllImport("gdi32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool GdiFlush();
}

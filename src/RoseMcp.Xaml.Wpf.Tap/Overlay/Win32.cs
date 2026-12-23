using System.Runtime.InteropServices;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The few window calls the overlay makes that WPF has no managed form of: placing a window that must not be
/// activated, reading the target's client rectangle in device pixels, and asking which window is under the
/// pointer.
/// </summary>
internal static class Win32
{
	public const int WsPopup = unchecked((int)0x80000000);
	public const int WsChild = 0x40000000;
	public const int WsExNoActivate = 0x08000000;
	public const int WsExToolWindow = 0x00000080;
	public const int WsExTransparent = 0x00000020;
	public const int WsExTopmost = 0x00000008;
	public const int WsExLayered = 0x00080000;
	public const int GwlStyle = -16;
	public const int GwlExStyle = -20;

	public const int WmMove = 0x0003;
	public const int WmSize = 0x0005;
	public const int WmShowWindow = 0x0018;
	public const int WmWindowPosChanged = 0x0047;
	public const int WmMouseActivate = 0x0021;
	public const int WmDpiChanged = 0x02E0;
	public const int MaNoActivate = 3;

	public const int SwHide = 0;
	public const int SwShowNoActivate = 4;

	public const uint SwpNoSize = 0x0001;
	public const uint SwpNoMove = 0x0002;
	public const uint SwpNoZOrder = 0x0004;
	public const uint SwpNoActivate = 0x0010;
	public const uint SwpNoOwnerZOrder = 0x0200;

	public const uint GaRootOwner = 3;

	public static readonly nint HwndTopmost = -1;
	public static readonly nint HwndNoTopmost = -2;

	[StructLayout(LayoutKind.Sequential)]
	public struct NativePoint
	{
		public int X;
		public int Y;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct NativeRect
	{
		public int Left;
		public int Top;
		public int Right;
		public int Bottom;
	}

	[DllImport("user32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool ShowWindow(nint window, int command);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool GetClientRect(nint window, out NativeRect rect);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool ClientToScreen(nint window, ref NativePoint point);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool GetCursorPos(out NativePoint point);

	[DllImport("user32.dll")]
	public static extern nint WindowFromPoint(NativePoint point);

	[DllImport("user32.dll")]
	public static extern nint GetAncestor(nint window, uint flags);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool IsWindowVisible(nint window);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	public static extern bool IsIconic(nint window);

	/// <summary>
	/// A window's style, extended style or other long, in a process of either width. 32-bit <c>user32.dll</c> has
	/// no <c>GetWindowLongPtrW</c> -- on x86 it is a macro for <c>GetWindowLongW</c> -- so binding the one name
	/// throws <see cref="EntryPointNotFoundException"/> in every x86 app, and the toolbar never comes up there.
	/// </summary>
	public static nint GetWindowLongPtr(nint window, int index) =>
		IntPtr.Size == 8 ? GetWindowLongPtr64(window, index) : GetWindowLong32(window, index);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
	private static extern nint GetWindowLongPtr64(nint window, int index);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
	private static extern int GetWindowLong32(nint window, int index);

	/// <summary>The pointer's position on the screen, in device pixels, or null where Windows will not say.</summary>
	public static System.Windows.Point? Cursor()
	{
		if (!GetCursorPos(out var point)) return null;

		return new System.Windows.Point(point.X, point.Y);
	}

	/// <summary>The window under a screen point, in device pixels. Click-through and fully transparent windows are passed over, as Windows passes them over for input.</summary>
	public static nint WindowAt(System.Windows.Point screen) =>
		WindowFromPoint(new NativePoint { X = (int)Math.Round(screen.X), Y = (int)Math.Round(screen.Y) });

	/// <summary>
	/// The client area of <paramref name="window"/> on the screen, in device pixels, or null where it has
	/// none to give: a destroyed window, or one with no client area at all.
	/// </summary>
	public static System.Windows.Int32Rect? ClientOnScreen(nint window)
	{
		if (!GetClientRect(window, out var client)) return null;

		// Both top corners, because a right-to-left window is mirrored: its client area starts at the right.
		var origin = new NativePoint();
		var across = new NativePoint { X = client.Right - client.Left };
		if (!ClientToScreen(window, ref origin) || !ClientToScreen(window, ref across)) return null;

		return new System.Windows.Int32Rect(Math.Min(origin.X, across.X), origin.Y, client.Right - client.Left, client.Bottom - client.Top);
	}
}

using System.Runtime.InteropServices;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// The machine's real pointer, for the one kind of test that has to click: whether an armed tap takes a click
/// away from the app it lands on can only be shown with input Windows itself delivers.
/// <para>
/// Every coordinate is in device pixels, the thread made per-monitor aware for each call so Windows does not
/// rescale what it is given. A click only goes where the app's own window is the one under the point, which
/// <see cref="WindowAt"/> lets a test check first, so a click on a busy desktop cannot land in somebody else's
/// window.
/// </para>
/// </summary>
internal static class RealPointer
{
	private const uint GaRootOwner = 3;
	private const int InputMouse = 0;
	private const uint LeftDown = 0x0002;
	private const uint LeftUp = 0x0004;
	private static readonly nint PerMonitorAwareV2 = -4;

	/// <summary>The top-level window, through its owners, under <paramref name="x"/>, <paramref name="y"/>.</summary>
	public static nint WindowAt(int x, int y) => Aware(() => GetAncestor(WindowFromPoint(new NativePoint { X = x, Y = y }), GaRootOwner));

	/// <summary>Moves the pointer to <paramref name="x"/>, <paramref name="y"/>.</summary>
	public static void MoveTo(int x, int y) => Aware(() => SetCursorPos(x, y));

	/// <summary>Presses and releases the left button where the pointer is. False where Windows took none of it, as on a locked desktop.</summary>
	public static bool Click()
	{
		var inputs = new[] { Button(LeftDown), Button(LeftUp) };
		return Aware(() => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>())) == inputs.Length;
	}

	/// <summary>Asks Windows to bring <paramref name="window"/> to the front. Windows may refuse a process that is not in the foreground itself.</summary>
	public static bool BringToFront(nint window) => SetForegroundWindow(window);

	private static Input Button(uint flags) => new() { Type = InputMouse, Mouse = new MouseInput { Flags = flags } };

	private static T Aware<T>(Func<T> work)
	{
		var before = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
		try
		{
			return work();
		}
		finally
		{
			if (before != 0) SetThreadDpiAwarenessContext(before);
		}
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct NativePoint
	{
		public int X;
		public int Y;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct MouseInput
	{
		public int Dx;
		public int Dy;
		public uint MouseData;
		public uint Flags;
		public uint Time;
		public nint ExtraInfo;
	}

	// The union's largest member is the mouse's, so the mouse alone gives the struct its size.
	[StructLayout(LayoutKind.Sequential)]
	private struct Input
	{
		public int Type;
		public MouseInput Mouse;
	}

	[DllImport("user32.dll")]
	private static extern nint SetThreadDpiAwarenessContext(nint context);

	[DllImport("user32.dll")]
	private static extern nint WindowFromPoint(NativePoint point);

	[DllImport("user32.dll")]
	private static extern nint GetAncestor(nint window, uint flags);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetCursorPos(int x, int y);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern uint SendInput(uint count, Input[] inputs, int size);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetForegroundWindow(nint window);
}

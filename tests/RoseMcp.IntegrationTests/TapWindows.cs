using System.Runtime.InteropServices;
using System.Text;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// The top-level windows a process shows, read the way a person's desktop sees them, for a test about a tap's
/// own windows: how many toolbars an app has, who owns them, whether one took activation.
/// </summary>
internal static class TapWindows
{
	/// <summary>The title the WPF tap gives its toolbar's window, which UI Automation also reads as its name.</summary>
	public const string WpfToolbarTitle = "RoseMCP toolbar";

	private const int GwlExStyle = -20;
	private const uint GaRootOwner = 3;

	/// <summary><c>WS_EX_NOACTIVATE</c>: a window a click does not activate.</summary>
	public const long NoActivate = 0x08000000;

	private delegate bool EnumWindowsProc(nint window, nint parameter);

	/// <summary>Every visible top-level window of process <paramref name="processId"/> titled <paramref name="title"/>.</summary>
	public static IReadOnlyList<nint> Titled(int processId, string title)
	{
		var found = new List<nint>();
		EnumWindows(
			(window, _) =>
			{
				GetWindowThreadProcessId(window, out var owner);
				var matches = owner == processId && IsWindowVisible(window) && TitleOf(window) == title;
				if (matches) found.Add(window);
				return true;
			},
			0);
		return found;
	}

	/// <summary>Waits up to <paramref name="bound"/> for process <paramref name="processId"/> to show at least one window titled <paramref name="title"/>, and returns what it shows then.</summary>
	public static async Task<IReadOnlyList<nint>> WaitForAsync(int processId, string title, TimeSpan bound, CancellationToken cancellationToken)
	{
		var deadline = DateTime.UtcNow + bound;
		while (true)
		{
			var windows = Titled(processId, title);
			if (windows.Count > 0 || DateTime.UtcNow > deadline) return windows;

			await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
		}
	}

	/// <summary>The window that has the keyboard and is active, or zero while none is.</summary>
	public static nint Foreground() => GetForegroundWindow();

	/// <summary>The window at the top of <paramref name="window"/>'s chain of owners.</summary>
	public static nint RootOwner(nint window) => GetAncestor(window, GaRootOwner);

	/// <summary>The process <paramref name="window"/> belongs to.</summary>
	public static int ProcessOf(nint window)
	{
		GetWindowThreadProcessId(window, out var process);
		return process;
	}

	/// <summary><paramref name="window"/>'s extended style bits.</summary>
	public static long ExtendedStyle(nint window) => (long)GetWindowLongPtr(window, GwlExStyle);

	private static string TitleOf(nint window)
	{
		var text = new StringBuilder(256);
		GetWindowText(window, text, text.Capacity);
		return text.ToString();
	}

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(nint window, out int processId);

	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool IsWindowVisible(nint window);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetWindowText(nint window, StringBuilder text, int capacity);

	[DllImport("user32.dll")]
	private static extern nint GetForegroundWindow();

	[DllImport("user32.dll")]
	private static extern nint GetAncestor(nint window, uint flags);

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
	private static extern nint GetWindowLongPtr(nint window, int index);
}

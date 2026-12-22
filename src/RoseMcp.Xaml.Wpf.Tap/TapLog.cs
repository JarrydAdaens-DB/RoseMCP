using System.Globalization;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// The WPF tap's log: <c>RoseMcp.Xaml.Wpf.Tap.log</c> in the work folder the host staged for the session, and
/// <c>%TEMP%\RoseMcp.Xaml.Wpf.Tap.early.log</c> before a session has named one, as the native taps do.
/// <para>
/// The early file exists because the moments before a work folder is known are the ones in which a tap fails
/// to connect or to greet, and a tap that logs nothing until it has succeeded leaves "it never ran" and "it
/// ran and failed" with the same evidence: none.
/// </para>
/// </summary>
internal static class TapLog
{
	private const string FileName = "RoseMcp.Xaml.Wpf.Tap.log";

	private static readonly object Gate = new();
	private static string? _path;

	/// <summary>Sends every line after this to the work folder <paramref name="workDir"/>, or back to the early file when it is empty.</summary>
	public static void UseFolder(string workDir)
	{
		lock (Gate) _path = workDir.Length == 0 ? null : Path.Combine(workDir, FileName);
	}

	/// <summary>One line, with the time and the thread. Never throws: a tap that cannot log goes on serving.</summary>
	public static void Write(string message)
	{
		lock (Gate)
		{
			try
			{
				var path = _path ?? Path.Combine(Path.GetTempPath(), "RoseMcp.Xaml.Wpf.Tap.early.log");
				var line = string.Create(
					CultureInfo.InvariantCulture,
					$"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [pid {Environment.ProcessId} tid {Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}");

				File.AppendAllText(path, line);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
			}
		}
	}
}

namespace RoseMcp.LiveApp.Debugging;

/// <summary>
/// What a target Rose launches finds in its environment beyond what this host has: the variable that turns XAML
/// source info on.
/// <para>
/// WPF records where an object was declared in markup only when <see cref="XamlSourceInfoVariable"/> is set as
/// the process starts (<c>XamlSourceInfoHelper</c>'s static constructor reads it once, before the first markup is
/// loaded) and XAML diagnostics have not been switched off. It does not ask for a debugger. Without it every
/// element and every setter comes back with no file and no line, which reads the same as "not set in markup".
/// WinUI 3 reads the same variable; a launch serves both, and a console app ignores it.
/// </para>
/// <para>
/// Set on this host and inherited, rather than passed as an environment block, because dbgshim's
/// <c>CreateProcessForLaunch</c> hands the block to <c>CreateProcessW</c> without
/// <c>CREATE_UNICODE_ENVIRONMENT</c>, so a block of its own would be read as ANSI and garble any path in it. The
/// host is a process per session and launches once, so nothing else sees the variable while it is set, and it is
/// put back as it was the moment the child exists.
/// </para>
/// </summary>
internal static class LaunchEnvironment
{
	/// <summary>The variable WPF, UWP and WinUI read to record each object's markup file and line.</summary>
	public const string XamlSourceInfoVariable = "ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO";

	/// <summary>
	/// Sets the variables a launched target starts with until the returned scope ends. One the person already set,
	/// even to <c>0</c>, is theirs and is left alone.
	/// </summary>
	public static IDisposable Apply()
	{
		var existing = Environment.GetEnvironmentVariable(XamlSourceInfoVariable);
		if (existing is not null) return Scope.Nothing;

		Environment.SetEnvironmentVariable(XamlSourceInfoVariable, "1");
		return new Scope(XamlSourceInfoVariable);
	}

	private sealed class Scope(string? variable) : IDisposable
	{
		public static readonly Scope Nothing = new(null);

		public void Dispose()
		{
			if (variable is not null) Environment.SetEnvironmentVariable(variable, null);
		}
	}
}

using System.Windows;

namespace Rose.ProbeApp.Wpf;

/// <summary>
/// The WPF probe app. Throws <see cref="RoseWpfStartupException"/> once as it starts, as the WinUI probe
/// throws its own, so a debugger launching it has a startup event to wait for.
/// </summary>
public partial class App : Application
{
	protected override void OnStartup(StartupEventArgs e)
	{
		base.OnStartup(e);

		try
		{
			throw new RoseWpfStartupException();
		}
		catch (RoseWpfStartupException)
		{
			// Swallowed on purpose; an attached debugger sees it first-chance.
		}
	}
}

/// <summary>Thrown once at startup.</summary>
internal sealed class RoseWpfStartupException : Exception
{
	public RoseWpfStartupException()
		: base("rose wpf probe started")
	{
	}
}

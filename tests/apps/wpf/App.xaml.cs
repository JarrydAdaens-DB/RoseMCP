using System.Windows;
using System.Windows.Threading;

namespace Rose.ProbeApp.Wpf;

/// <summary>
/// The WPF probe app. Throws <see cref="RoseWpfStartupException"/> once as it starts, as the WinUI probe
/// throws its own, so a debugger launching it has a startup event to wait for.
/// </summary>
public partial class App : Application
{
	protected override void OnStartup(StartupEventArgs e)
	{
		if (e.Args.Contains("--sign-in")) SignInFirst();
		else StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);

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

	/// <summary>
	/// With <c>--sign-in</c>, shows a small window first and the main one eight seconds later, closing the first as it
	/// opens, as an app with a sign-in or a splash window does. Long enough for a tap to have covered the first.
	/// </summary>
	private void SignInFirst()
	{
		var signIn = new Window { Title = "Rose WPF Probe, sign in", Width = 420, Height = 200 };
		signIn.Show();

		var signedIn = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
		signedIn.Tick += (_, _) =>
		{
			signedIn.Stop();
			MainWindow = new MainWindow();
			MainWindow.Show();
			signIn.Close();
		};
		signedIn.Start();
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

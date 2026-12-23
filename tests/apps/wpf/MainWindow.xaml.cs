using System.Windows;
using System.Windows.Threading;

namespace Rose.ProbeApp.Wpf;

/// <summary>
/// The main window. Named, inspectable elements for the visual-tree and property tests, and a
/// <see cref="Tick"/> the debugger tests can trace, break on and read locals from, which throws
/// <see cref="RoseWpfProbeException"/> so exception capture can be exercised -- the WinUI probe's members,
/// by the same names.
/// <para>
/// <c>--second-window</c> on the command line opens <see cref="SecondWindow"/> at startup and <c>--popup</c>
/// opens <c>ProbePopup</c>, so a test can have every kind of root without clicking anything; the two buttons
/// do the same for a person. <c>--report-layout</c> writes where the clickable elements are, for a test that
/// clicks them with the real pointer.
/// </para>
/// </summary>
public partial class MainWindow : Window
{
	/// <summary>
	/// Ticks between Transient leaving the tree and coming back, and between coming back and leaving again.
	/// Present for most of the cycle, because a test has to find and select it before it can watch it go.
	/// </summary>
	private const int TransientAbsentTicks = 2;
	private const int TransientCycleTicks = 10;

	private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
	private readonly UIElement _transient;
	private SecondWindow? _second;
	private int _ticks;
	private int _clicks;
	private int _presses;
	private int _releases;

	public MainWindow()
	{
		InitializeComponent();
		_transient = Transient;
		_timer.Tick += (_, _) => Tick();
		_timer.Start();

		var arguments = Environment.GetCommandLineArgs();
		Loaded += (_, _) =>
		{
			if (arguments.Contains("--second-window")) ShowSecondWindow();
			if (arguments.Contains("--edit-window")) new EditWindow { Owner = this }.Show();
			if (arguments.Contains("--popup")) ProbePopup.IsOpen = true;
			if (arguments.Contains("--report-layout")) Dispatcher.BeginInvoke(ReportLayout, DispatcherPriority.ContextIdle);
		};
	}

	/// <summary>
	/// Writes where the elements a test clicks are on the screen to standard output, one
	/// <c>layout {name} {left} {top} {width} {height}</c> line each in device pixels, for <c>--report-layout</c>: a
	/// test that drives the real pointer has to know where to put it, and the app is the one place that knows.
	/// Only elements outside the churn are reported, so nothing moves after it is written.
	/// </summary>
	private void ReportLayout()
	{
		foreach (var element in new FrameworkElement[] { Templated, Pane, PopupContent })
		{
			if (PresentationSource.FromVisual(element) is null) continue;

			var topLeft = element.PointToScreen(new Point(0, 0));
			var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
			Console.Out.WriteLine(FormattableString.Invariant($"layout {element.Name} {topLeft.X:0} {topLeft.Y:0} {bottomRight.X - topLeft.X:0} {bottomRight.Y - topLeft.Y:0}"));
		}

		Console.Out.Flush();
	}

	private void Tick()
	{
		_ticks++;
		Counter.Text = "ticks: " + _ticks;
		CycleTransient();

		try
		{
			throw new RoseWpfProbeException(_ticks);
		}
		catch (RoseWpfProbeException)
		{
			// Swallowed on purpose; an attached debugger sees it first-chance.
		}
	}

	private void CycleTransient()
	{
		var phase = _ticks % TransientCycleTicks;
		if (phase == 0)
		{
			RemoveTransient();
		}
		else if (phase == TransientAbsentTicks)
		{
			RestoreTransient();
		}
	}

	/// <summary>Takes Transient out of the tree, and says so with an exception a test can wait for.</summary>
	private void RemoveTransient()
	{
		if (!ChurnStack.Children.Contains(_transient)) return;

		ChurnStack.Children.Remove(_transient);

		try
		{
			throw new RoseWpfTransientRemovedException(_ticks);
		}
		catch (RoseWpfTransientRemovedException)
		{
			// Swallowed on purpose; an attached debugger sees it first-chance.
		}
	}

	/// <summary>
	/// Puts the same instance back, at the front, so a handle stays valid across a removal and Anchor moves
	/// every cycle.
	/// </summary>
	private void RestoreTransient()
	{
		if (ChurnStack.Children.Contains(_transient)) return;

		ChurnStack.Children.Insert(0, _transient);
	}

	private void ShowSecondWindow()
	{
		if (_second is { IsLoaded: true }) return;

		_second = new SecondWindow { Owner = this };
		_second.Show();
	}

	/// <summary>
	/// Opens a modal dialog holding one button, and writes where the button is and when it is clicked, for a test that a
	/// dialog takes the mouse while a pointer mode is armed.
	/// </summary>
	internal void ShowDialogWithButton()
	{
		var button = new System.Windows.Controls.Button { Content = "ok", Width = 160, Height = 60 };
		var dialog = new Window { Title = "Rose WPF Probe, dialog", Width = 300, Height = 200, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = button };
		button.Click += (_, _) => Console.Out.WriteLine("dialog clicked");
		dialog.ContentRendered += (_, _) =>
		{
			var at = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
			Console.Out.WriteLine(FormattableString.Invariant($"dialog {at.X:0} {at.Y:0}"));
		};
		dialog.ShowDialog();
	}

	private void OnOpenSecondClick(object sender, RoutedEventArgs e) => ShowSecondWindow();

	private void OnOpenPopupClick(object sender, RoutedEventArgs e) => ProbePopup.IsOpen = !ProbePopup.IsOpen;

	/// <summary>
	/// Says the button was clicked, twice: on the counter, which the next tick overwrites, and in the button's
	/// <c>Tag</c> as <c>clicks: {n}</c>, which nothing else writes, so a test can tell later whether a click reached it.
	/// </summary>
	private void OnTemplatedClick(object sender, RoutedEventArgs e)
	{
		Counter.Text = "clicked at tick " + _ticks;
		Templated.Tag = "clicks: " + ++_clicks;
	}

	/// <summary>
	/// Counts a press reaching the button, in <c>TemplatedPointer</c>. A preview event, because it arrives whether
	/// or not the press goes on to be a click: <c>Click</c> alone cannot tell a release the overlay kept from the app
	/// from one that reached a button which never saw the press.
	/// </summary>
	private void OnTemplatedPress(object sender, System.Windows.Input.MouseButtonEventArgs e)
	{
		_presses++;
		ShowPointer();
	}

	/// <summary>Counts a release reaching the button, in <c>TemplatedPointer</c>.</summary>
	private void OnTemplatedRelease(object sender, System.Windows.Input.MouseButtonEventArgs e)
	{
		_releases++;
		ShowPointer();
	}

	private void ShowPointer() => TemplatedPointer.Text = FormattableString.Invariant($"presses: {_presses}, releases: {_releases}");
}

/// <summary>The distinctively named exception the live-app tests look for in the event stream.</summary>
internal sealed class RoseWpfProbeException(int tick) : Exception("rose wpf probe tick " + tick)
{
	public int Tick { get; } = tick;
}

/// <summary>Thrown when Transient leaves the visual tree, which is how a test knows a removal happened.</summary>
internal sealed class RoseWpfTransientRemovedException(int tick) : Exception("rose wpf transient removed at tick " + tick)
{
	public int Tick { get; } = tick;
}

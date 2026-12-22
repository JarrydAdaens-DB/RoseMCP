using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

using RoseMcp.Broker;
using RoseMcp.Contracts;

using static RoseMcp.IntegrationTests.ProbeTargetSession;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// Picking on the WPF probe through RoseMCP's WPF tap: arming select mode, selecting by handle, deselecting,
/// going idle, a pick clearing itself when its element leaves the tree, and a real click picking what it lands on
/// without the app receiving it. The WPF copies of the classic UWP probe's overlay tests, asserting what those
/// assert, and one they cannot: the UWP suite stops at the armed state, while a WPF probe is an ordinary desktop
/// window the suite can click.
/// <para>
/// Each test attaches to an app of its own, as the read tests do: a WPF probe starts in about a second, and a test
/// that arms or picks changes app-wide state another test would otherwise inherit.
/// </para>
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfOverlayTests(WpfProbeApp wpf)
{
	/// <summary>
	/// Select mode arms and the tap confirms it with the area it covers; arming again with Just my XAML off turns
	/// the toolbar's switch off; nothing is picked until somebody clicks; a deselect with nothing picked says so;
	/// and idle gives the app its clicks back. The toolbar is never part of the tree.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Arms_interactive_select_mode_on_the_wpf_probe()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: false, cancellationToken);
		var session = app.Session;

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(tree.Detail is null).ShouldBeTrue($"expected a tree, got detail: {tree.Detail}");
		tree.Nodes.ShouldNotContain(node => node.Name == "__RoseMcpOverlay");
		tree.Nodes.ShouldContain(node => node.Name == "Caption");

		var selectMode = await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, cancellationToken);
		selectMode.Armed.ShouldBeTrue($"expected select mode to arm; got: {selectMode.Detail}");
		selectMode.JustMyXaml.ShouldBeTrue();
		selectMode.Mode.ShouldBe("select");

		var withoutFilter = await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: false, cancellationToken);
		withoutFilter.Armed.ShouldBeTrue($"expected select mode to arm; got: {withoutFilter.Detail}");
		withoutFilter.JustMyXaml.ShouldBeFalse("an unfiltered arm reports no just-my-xaml filter");

		var afterDisabling = await session.ReadXamlSelectionAsync(cancellationToken);
		afterDisabling.JustMyXaml.ShouldBeFalse("arming without the filter turns the toolbar's switch off");

		var selection = await session.ReadXamlSelectionAsync(cancellationToken);
		selection.Selected.ShouldBeFalse("select mode arms with nothing selected");
		selection.Armed.ShouldBeTrue($"expected the toolbar to report select mode armed; got: {selection.Detail}");
		selection.Detail.ShouldNotBeNull();

		var cleared = await session.ClearXamlSelectionAsync(cancellationToken);
		cleared.Selected.ShouldBeFalse();
		(cleared.Detail ?? string.Empty).ShouldContain("nothing", Case.Insensitive);
		cleared.Armed.ShouldBeTrue("deselecting is not leaving the mode");

		var idle = await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: false, cancellationToken);
		idle.Armed.ShouldBeFalse($"expected select mode to disarm; got: {idle.Detail}");
		idle.Mode.ShouldBe("idle");
	}

	/// <summary>
	/// Selecting by handle, with no hit test in the path: the element and its ancestors outwards are the stack, it
	/// reads back as the selection, its handle drives a properties read, and clearing it says it cleared.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Selects_a_xaml_element_by_handle_without_a_click()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: false, cancellationToken);
		var session = app.Session;

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var pane = tree.Nodes.FirstOrDefault(node => node.Name == "Pane");
		pane.ShouldNotBeNull();

		var selected = await session.SelectXamlElementAsync(pane!.Handle, cancellationToken);
		selected.Selected.ShouldBeTrue($"expected a selection; got: {selected.Detail}");
		selected.Handle.ShouldBe(pane.Handle);
		selected.Name.ShouldBe("Pane");
		selected.TypeName.ShouldBe("System.Windows.Controls.Border");
		selected.Address.ShouldBe("#Pane");
		selected.Mode.ShouldBe("idle", "selecting by handle arms nothing");

		selected.Candidates.ShouldContain(candidate => candidate.Name == "Panel");
		selected.Candidates.ShouldContain(candidate => candidate.Name == "RootGrid");
		selected.Candidates[0].IsFrameworkType.ShouldBeTrue("a Border is WPF's own type");

		var reread = await session.ReadXamlSelectionAsync(cancellationToken);
		reread.Selected.ShouldBeTrue();
		reread.Handle.ShouldBe(pane.Handle);

		var properties = await session.ReadXamlPropertiesAsync(selected.Handle, includeDefaults: false, cancellationToken);
		(properties.Detail is null).ShouldBeTrue($"expected properties, got detail: {properties.Detail}");
		properties.Properties.ShouldContain(property => property.Name == "CornerRadius");

		var cleared = await session.ClearXamlSelectionAsync(cancellationToken);
		cleared.Selected.ShouldBeFalse("deselecting clears a selection made by handle");
		(cleared.Detail ?? string.Empty).ShouldContain("cleared", Case.Insensitive);

		var after = await session.ReadXamlSelectionAsync(cancellationToken);
		after.Selected.ShouldBeFalse();
		(after.Detail ?? string.Empty).ShouldNotContain("removed from the visual tree", Case.Sensitive, "a deliberate deselect leaves no note about the pick going away");
	}

	/// <summary>
	/// A handle the tap never issued is refused with a sentence: the tap's handles start far above the small
	/// numbers a caller sends meaning "not an element", so <c>selecthandle 1</c> cannot pick the first window.
	/// An element in an open popup is selected like any other.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Refuses_to_select_a_handle_that_is_not_an_element()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: false, cancellationToken);
		var session = app.Session;

		var tree = await session.ReadXamlTreeAsync(cancellationToken);

		var refused = await session.SelectXamlElementAsync(1, cancellationToken);
		refused.Selected.ShouldBeFalse("a refused selection selects nothing");
		refused.Detail.ShouldNotBeNull();

		var popupContent = tree.Nodes.FirstOrDefault(node => node.Name == "PopupContent");
		popupContent.ShouldNotBeNull("the probe was started with its popup open");

		var inPopup = await session.SelectXamlElementAsync(popupContent!.Handle, cancellationToken);
		inPopup.Selected.ShouldBeTrue($"an element in an open popup can be selected; got: {inPopup.Detail}");
		inPopup.Name.ShouldBe("PopupContent");

		(await session.ClearXamlSelectionAsync(cancellationToken)).Selected.ShouldBeFalse();
	}

	/// <summary>
	/// A selection whose element leaves the visual tree is cleared, and says why in the words the host shows. The
	/// probe's Transient border leaves and comes back as the same instance on a cycle, so nothing about its handle
	/// can serve as a liveness test.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Clears_a_selection_whose_element_leaves_the_tree()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: false, cancellationToken);
		var session = app.Session;

		var selected = await SelectTransientAsync(session, cancellationToken);
		selected.Selected.ShouldBeTrue($"expected to select Transient; got: {selected.Detail}");
		selected.Name.ShouldBe("Transient");

		// Transient leaves the tree once every five seconds, so within twelve it has left at least once.
		var after = selected;
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(12);
		while (after.Selected && DateTime.UtcNow < deadline)
		{
			await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
			after = await session.ReadXamlSelectionAsync(cancellationToken);
		}

		after.Selected.ShouldBeFalse("an element leaving the tree clears the selection");
		after.Handle.ShouldBe(0ul);
		(after.Detail ?? string.Empty).ShouldContain("removed from the visual tree", Case.Sensitive);
	}

	/// <summary>
	/// Armed, a real click on the probe's button picks the element under it and never reaches the app: the probe
	/// counts every press and release that reaches the button, and neither arrives -- the release included, which
	/// a click handler alone could not show, since a button that never saw the press raises no click whatever
	/// happens to its release. Select goes idle after the pick, the stack under the click names the button, and a
	/// later click reaches the app again, counted the same way. Over an open popup the click picks the popup's
	/// content rather than the window behind it.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Picks_the_element_a_click_lands_on_and_keeps_the_click_from_the_app()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: true, cancellationToken);
		var session = app.Session;

		var templated = await app.LayoutOfAsync("Templated", cancellationToken);
		var popup = await app.LayoutOfAsync("PopupContent", cancellationToken);
		var (x, y) = Centre(templated);
		app.MakeClickable(x, y);

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var button = tree.Nodes.Single(node => node.Name == "Templated");
		var pointer = tree.Nodes.Single(node => node.Name == "TemplatedPointer");

		var armed = await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, cancellationToken);
		armed.Armed.ShouldBeTrue($"expected select mode to arm; got: {armed.Detail}");

		var picked = await ClickAndReadAsync(session, x, y, cancellationToken);
		picked.Selected.ShouldBeTrue($"a click while armed picks what it lands on; got: {picked.Detail}");
		picked.Candidates.ShouldContain(candidate => candidate.Name == "Templated", $"the stack under the click names the button; got {Names(picked)}");
		picked.Mode.ShouldBe("idle", "picking is the end of select mode");
		(await ClicksAsync(session, button.Handle, cancellationToken)).ShouldBeEmpty("the click picked the button and never reached it");
		(await TextOfAsync(session, pointer.Handle, cancellationToken)).ShouldBe("presses: 0, releases: 0", "neither the press nor the release of a pick reaches the button");

		var (popupX, popupY) = Centre(popup);
		app.MakeClickable(popupX, popupY);
		(await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, cancellationToken)).Armed.ShouldBeTrue();
		var inPopup = await ClickAndReadAsync(session, popupX, popupY, cancellationToken, unlike: picked.Handle);
		inPopup.Candidates.ShouldContain(candidate => candidate.Name == "PopupContent", $"a click over an open popup picks the popup's content; got {Names(inPopup)}");

		// Idle, the app has its clicks back.
		RealPointer.MoveTo(x, y);
		RealPointer.Click().ShouldBeTrue();
		var clicks = string.Empty;
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
		while (clicks.Length == 0 && DateTime.UtcNow < deadline)
		{
			await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
			clicks = await ClicksAsync(session, button.Handle, cancellationToken);
		}

		clicks.ShouldBe("clicks: 1", "with the mode idle the button takes the click, and it is the first the button has had");
		(await TextOfAsync(session, pointer.Handle, cancellationToken)).ShouldBe("presses: 1, releases: 1", "the probe counts a press and a release that do reach the button");
		(await session.ClearXamlSelectionAsync(cancellationToken)).Selected.ShouldBeFalse();
	}

	private static async Task<LiveXamlSelection> ClickAndReadAsync(LiveAppSession session, int x, int y, CancellationToken cancellationToken, ulong unlike = 0)
	{
		// A move first, as a person's pointer arrives before it presses, so the hover is drawn too.
		RealPointer.MoveTo(x - 2, y - 2);
		await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
		RealPointer.MoveTo(x, y);
		await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
		if (!RealPointer.Click()) MachineLimit.Reached("Windows took no input from SendInput: the desktop is locked or not interactive.");

		var selection = await session.ReadXamlSelectionAsync(cancellationToken);
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
		while ((!selection.Selected || selection.Handle == unlike || selection.Mode != "idle") && DateTime.UtcNow < deadline)
		{
			await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
			selection = await session.ReadXamlSelectionAsync(cancellationToken);
		}

		return selection;
	}

	// What the probe's button wrote in its Tag when it was clicked, or empty while it never has been.
	private static async Task<string> ClicksAsync(LiveAppSession session, ulong button, CancellationToken cancellationToken)
	{
		var properties = await session.ReadXamlPropertiesAsync(button, includeDefaults: false, cancellationToken);
		return properties.Properties.FirstOrDefault(property => property.Name == "Tag")?.Value ?? string.Empty;
	}

	// The Text of a TextBlock the probe writes to, read through the tap.
	private static async Task<string> TextOfAsync(LiveAppSession session, ulong textBlock, CancellationToken cancellationToken)
	{
		var properties = await session.ReadXamlPropertiesAsync(textBlock, includeDefaults: false, cancellationToken);
		return properties.Properties.FirstOrDefault(property => property.Name == "Text")?.Value ?? string.Empty;
	}

	private static string Names(LiveXamlSelection selection) =>
		string.Join(", ", selection.Candidates.Select(candidate => candidate.Name ?? candidate.TypeName));

	private static (int X, int Y) Centre(int[] rect) => (rect[0] + (rect[2] / 2), rect[1] + (rect[3] / 2));

	private static async Task<LiveXamlSelection> SelectTransientAsync(LiveAppSession session, CancellationToken cancellationToken)
	{
		LiveXamlSelection last = new() { Detail = "Transient never appeared in the tree." };
		for (var attempt = 0; attempt < 20; attempt++)
		{
			var tree = await session.ReadXamlTreeAsync(cancellationToken);
			if (tree.Nodes.FirstOrDefault(node => node.Name == "Transient") is { } transient)
			{
				last = await session.SelectXamlElementAsync(transient.Handle, cancellationToken);
				if (last.Selected) return last;
			}

			await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken);
		}

		return last;
	}

	private async Task<AttachedApp> AttachedAppAsync(bool reportLayout, CancellationToken cancellationToken)
	{
		var executable = await wpf.TakeAsync(cancellationToken);

		var start = new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(executable),
			RedirectStandardOutput = reportLayout,
		};
		start.ArgumentList.Add("--popup");
		if (reportLayout) start.ArgumentList.Add("--report-layout");

		var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
		var layout = new ConcurrentDictionary<string, int[]>(StringComparer.Ordinal);
		if (reportLayout)
		{
			child.OutputDataReceived += (_, line) =>
			{
				var fields = line.Data?.Split(' ') ?? [];
				if (fields.Length == 6 && fields[0] == "layout")
				{
					layout[fields[1]] = [.. fields.Skip(2).Select(field => int.Parse(field, CultureInfo.InvariantCulture))];
				}
			};
			child.BeginOutputReadLine();
		}

		try
		{
			await WaitForWindowAsync(child, cancellationToken);
			var manager = CreateManager();
			var session = await manager.StartAsync(AttachTo(child.Id), cancellationToken);
			session.Describe().State.ShouldBe(LiveAppSessionState.Ready);
			return new AttachedApp(child, manager, session, layout);
		}
		catch
		{
			if (!child.HasExited) child.Kill(entireProcessTree: true);
			child.Dispose();
			throw;
		}
	}

	private static async Task WaitForWindowAsync(Process child, CancellationToken cancellationToken)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
		while (DateTime.UtcNow < deadline)
		{
			if (child.HasExited) throw new InvalidOperationException($"The WPF probe exited with code {child.ExitCode} before it opened a window.");

			child.Refresh();
			if (child.MainWindowHandle != nint.Zero) return;

			await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
		}

		throw new TimeoutException("The WPF probe did not open a window within 30 seconds.");
	}

	/// <summary>An app this test started, the manager that attached to it and the session it holds, all ended together.</summary>
	private sealed class AttachedApp(Process child, LiveAppSessionManager manager, LiveAppSession session, ConcurrentDictionary<string, int[]> layout) : IAsyncDisposable
	{
		public LiveAppSession Session { get; } = session;

		/// <summary>Where the probe says <paramref name="name"/> is on the screen: left, top, width, height in device pixels.</summary>
		public async Task<int[]> LayoutOfAsync(string name, CancellationToken cancellationToken)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
			while (DateTime.UtcNow < deadline)
			{
				if (layout.TryGetValue(name, out var rect)) return rect;

				await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
			}

			throw new TimeoutException($"The WPF probe did not report where {name} is within 15 seconds.");
		}

		/// <summary>
		/// Brings the probe to the front and checks its own window is what is under the point, so the click this
		/// precedes lands in the probe and nowhere else on the desktop.
		/// </summary>
		public void MakeClickable(int x, int y)
		{
			child.Refresh();
			var window = child.MainWindowHandle;
			RealPointer.BringToFront(window);

			var under = RealPointer.WindowAt(x, y);
			if (under != window)
			{
				MachineLimit.Reached($"Another window covers the WPF probe at {x},{y} on this desktop, so a click there would not land in it.");
			}
		}

		public async ValueTask DisposeAsync()
		{
			try
			{
				await manager.DisposeAsync();
			}
			finally
			{
				if (!child.HasExited) child.Kill(entireProcessTree: true);
				child.Dispose();
			}
		}
	}
}

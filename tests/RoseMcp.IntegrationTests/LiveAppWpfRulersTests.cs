using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

using RoseMcp.Broker;
using RoseMcp.Contracts;

using static RoseMcp.IntegrationTests.ProbeTargetSession;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// Rulers on the WPF probe through RoseMCP's WPF tap: arming the mode, anchoring it, switching to Select over the
/// same capture and back to idle -- the WPF copy of the classic UWP probe's rulers test -- and what the UWP suite
/// cannot reach, the clicks that pin, re-anchor and unpin, driven with the real pointer on an ordinary desktop
/// window.
/// <para>
/// What is drawn -- the bands, the dimension lines and their numbers -- is not on the wire, so these assert every
/// path the drawing hangs off: the drawing runs on the app's UI thread inside those requests and clicks, so a throw
/// in it arrives here as a pick that never changed or a request the tap never answered. Each test attaches to an
/// app of its own, as the overlay tests do, because arming and picking are app-wide.
/// </para>
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfRulersTests(WpfProbeApp wpf)
{
	/// <summary>
	/// Rulers arms and the tap reports the mode by name, not only as armed: rulers captures the pointer as Select
	/// does, so a host that only knew Select would call an app nobody can click idle. Anchoring by handle keeps the
	/// mode, unlike a pick in Select; arming Select switches over the capture already up; deselect clears the
	/// anchor; idle gives the app back.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Arms_rulers_mode_and_anchors_it_on_an_element()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: false, cancellationToken);
		var session = app.Session;

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var pane = tree.Nodes.FirstOrDefault(node => node.Name == "Pane");
		pane.ShouldNotBeNull();

		var rulers = await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: true, cancellationToken, mode: "rulers");
		rulers.Armed.ShouldBeTrue($"expected rulers mode to arm; got: {rulers.Detail}");
		rulers.Mode.ShouldBe("rulers");

		var armed = await session.ReadXamlSelectionAsync(cancellationToken);
		armed.Mode.ShouldBe("rulers", "the mode is read back from the overlay rather than echoed from the request");
		armed.Armed.ShouldBeTrue();

		var anchored = await session.SelectXamlElementAsync(pane!.Handle, cancellationToken);
		anchored.Selected.ShouldBeTrue($"expected an anchor; got: {anchored.Detail}");
		anchored.Name.ShouldBe("Pane");
		anchored.Mode.ShouldBe("rulers", "anchoring is the middle of rulers mode, not the end of it");

		var select = await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: true, cancellationToken, mode: "select");
		select.Mode.ShouldBe("select");
		select.Armed.ShouldBeTrue($"expected select mode to arm over the capture already up; got: {select.Detail}");

		var cleared = await session.ClearXamlSelectionAsync(cancellationToken);
		cleared.Selected.ShouldBeFalse("deselecting clears the anchor");

		var idle = await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: false, cancellationToken);
		idle.Armed.ShouldBeFalse($"expected the overlay to go idle; got: {idle.Detail}");
		idle.Mode.ShouldBe("idle");
	}

	/// <summary>
	/// With an anchor, a real click on another element pins the measurement and leaves the anchor where it is; a
	/// second click on the pinned element anchors there instead; a click on the anchor lets the pin go and changes
	/// nothing else. None of those clicks reaches the app, the mode stays rulers throughout, and once idle the app
	/// has its clicks back. With nothing anchored, the first click anchors.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Pins_reanchors_and_unpins_with_real_clicks_that_never_reach_the_app()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: true, cancellationToken);
		var session = app.Session;

		var templated = await app.LayoutOfAsync("Templated", cancellationToken);
		var paneLayout = await app.LayoutOfAsync("Pane", cancellationToken);
		var (x, y) = Centre(templated);
		app.MakeClickable(x, y);

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var button = tree.Nodes.Single(node => node.Name == "Templated");
		var pane = tree.Nodes.Single(node => node.Name == "Pane");

		// Nothing anchored: the first click anchors on what it lands on, and the mode carries on.
		(await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: true, cancellationToken, mode: "rulers")).Armed.ShouldBeTrue();
		var first = await ClickUntilAsync(session, x, y, selection => selection.Selected, cancellationToken);
		first.Selected.ShouldBeTrue($"with nothing anchored a click anchors; got: {first.Detail}");
		first.Candidates.ShouldContain(candidate => candidate.Name == "Templated", $"the anchor's stack names the button; got {Names(first)}");
		first.Mode.ShouldBe("rulers", "anchoring does not end rulers mode");

		// Anchor on the Pane by handle, then pin to the button: the anchor stays.
		(await session.SelectXamlElementAsync(pane.Handle, cancellationToken)).Selected.ShouldBeTrue();
		var pinned = await ClickAndSettleAsync(session, x, y, cancellationToken);
		pinned.Handle.ShouldBe(pane.Handle, "a click on another element pins the measurement to it and leaves the anchor");
		pinned.Mode.ShouldBe("rulers");

		// The pinned element clicked again: anchored there.
		var reanchored = await ClickUntilAsync(session, x, y, selection => selection.Selected && selection.Handle != pane.Handle, cancellationToken);
		reanchored.Handle.ShouldNotBe(pane.Handle, "a second click on the pinned element anchors there");
		reanchored.Candidates.ShouldContain(candidate => candidate.Name == "Templated", $"the new anchor's stack names the button; got {Names(reanchored)}");
		reanchored.Mode.ShouldBe("rulers");

		// The anchor clicked: the pin goes, if there was one, and the anchor stays.
		var unpinned = await ClickAndSettleAsync(session, x, y, cancellationToken);
		unpinned.Handle.ShouldBe(reanchored.Handle, "a click on the anchor lets a pin go and moves nothing");
		unpinned.Mode.ShouldBe("rulers");

		// A click inside the Pane's padding pins to the Pane itself, and still leaves the anchor.
		var (paneX, paneY) = (paneLayout[0] + (paneLayout[2] / 2), paneLayout[1] + 6);
		app.MakeClickable(paneX, paneY);
		var pinnedToPane = await ClickAndSettleAsync(session, paneX, paneY, cancellationToken);
		pinnedToPane.Handle.ShouldBe(reanchored.Handle);

		(await ClicksAsync(session, button.Handle, cancellationToken)).ShouldBeEmpty("no click in rulers mode reached the button");

		var idle = await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: false, cancellationToken);
		idle.Mode.ShouldBe("idle");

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
		(await session.ClearXamlSelectionAsync(cancellationToken)).Selected.ShouldBeFalse();
	}

	private static async Task Press(int x, int y, CancellationToken cancellationToken)
	{
		// A move first, as a person's pointer arrives before it presses, so the hover and the measurement are drawn.
		RealPointer.MoveTo(x - 2, y - 2);
		await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
		RealPointer.MoveTo(x, y);
		await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
		if (!RealPointer.Click()) MachineLimit.Reached("Windows took no input from SendInput: the desktop is locked or not interactive.");
	}

	// Clicks, then reads the selection until it says what is wanted or five seconds pass.
	private static async Task<LiveXamlSelection> ClickUntilAsync(LiveAppSession session, int x, int y, Func<LiveXamlSelection, bool> wanted, CancellationToken cancellationToken)
	{
		await Press(x, y, cancellationToken);

		var selection = await session.ReadXamlSelectionAsync(cancellationToken);
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
		while (!wanted(selection) && DateTime.UtcNow < deadline)
		{
			await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
			selection = await session.ReadXamlSelectionAsync(cancellationToken);
		}

		return selection;
	}

	// Clicks where the selection is expected not to change, and reads it once the click has had time to land.
	private static async Task<LiveXamlSelection> ClickAndSettleAsync(LiveAppSession session, int x, int y, CancellationToken cancellationToken)
	{
		await Press(x, y, cancellationToken);
		await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken);
		return await session.ReadXamlSelectionAsync(cancellationToken);
	}

	// What the probe's button wrote in its Tag when it was clicked, or empty while it never has been.
	private static async Task<string> ClicksAsync(LiveAppSession session, ulong button, CancellationToken cancellationToken)
	{
		var properties = await session.ReadXamlPropertiesAsync(button, includeDefaults: false, cancellationToken);
		return properties.Properties.FirstOrDefault(property => property.Name == "Tag")?.Value ?? string.Empty;
	}

	private static string Names(LiveXamlSelection selection) =>
		string.Join(", ", selection.Candidates.Select(candidate => candidate.Name ?? candidate.TypeName));

	private static (int X, int Y) Centre(int[] rect) => (rect[0] + (rect[2] / 2), rect[1] + (rect[3] / 2));

	private async Task<AttachedApp> AttachedAppAsync(bool reportLayout, CancellationToken cancellationToken)
	{
		var executable = await wpf.TakeAsync(cancellationToken);

		var start = new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(executable),
			RedirectStandardOutput = reportLayout,
		};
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
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
			child.Refresh();
			while (child.MainWindowHandle == nint.Zero)
			{
				if (child.HasExited) throw new InvalidOperationException($"The WPF probe exited with code {child.ExitCode} before it opened a window.");
				if (DateTime.UtcNow > deadline) throw new TimeoutException("The WPF probe did not open a window within 30 seconds.");

				await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
				child.Refresh();
			}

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

		/// <summary>Brings the probe to the front and checks its own window is under the point, so a click lands in the probe and nowhere else.</summary>
		public void MakeClickable(int x, int y)
		{
			child.Refresh();
			var window = child.MainWindowHandle;
			RealPointer.BringToFront(window);

			if (RealPointer.WindowAt(x, y) != window)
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

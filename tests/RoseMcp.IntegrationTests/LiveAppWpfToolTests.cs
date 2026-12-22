using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;

using RoseMcp.Broker;
using RoseMcp.Contracts;

using static RoseMcp.IntegrationTests.ProbeTargetSession;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// The WPF toolbar's own tools on the WPF probe: the Delay chip's menu and countdown, Magnify's scale and pixel
/// lens, and the Ask chip, each driven as a person drives it -- by pressing chips -- and checked where the host sees
/// the result: the mode a selection read reports, the transform a properties read finds on the app's content, and
/// the press the host collects off <c>ask</c>.
/// <para>
/// The chips are pressed through UI Automation from inside the probe (<c>--drive-toolbar</c>), the way a screen
/// reader presses them, so these run with no pointer and on a desktop that takes no input. The one exception is
/// the lens, which reads what is under the pointer and so needs the real one. The UWP and WinUI suites have no
/// counterpart: their toolbars are inside a packaged app a test cannot press, and their ask is proven at the pipe
/// with a fake provider (<c>XamlProviderPipeTests</c>).
/// </para>
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfToolTests(WpfProbeApp wpf)
{
	private const string DelayChip = "Delay before select*";
	private const string SelectChip = "Select element*";
	private const string MagnifyChip = "Magnify*";
	private const string ScaleChip = "Scale the app itself*";
	private const string AskChip = "Ask an agent about this*";

	/// <summary>
	/// The Delay chip's menu sets the delay, which the chip then names; with a delay set, Select counts down with the
	/// mode still idle -- the app is not captured -- and arms select when it runs out; pressing Select during a
	/// countdown cancels it, and nothing arms.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Delay_menu_sets_the_delay_and_select_arms_when_the_countdown_runs_out()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: false, cancellationToken);
		var session = app.Session;
		await app.WaitForToolbarAsync(cancellationToken);

		(await app.DriveAsync($"name {DelayChip}", cancellationToken)).ShouldBe("name Delay before select: No delay");
		(await app.DriveAsync($"invoke {DelayChip}", cancellationToken)).ShouldBe($"invoked {DelayChip}");
		(await app.DriveAsync("invoke 3-second delay", cancellationToken)).ShouldBe("invoked 3-second delay", "the menu is open under the chip");
		(await app.DriveAsync($"name {DelayChip}", cancellationToken)).ShouldBe("name Delay before select: 3-second delay", "the chip says the delay it holds");
		(await app.DriveAsync("name 3-second delay", cancellationToken)).ShouldBe("missing", "choosing closes the menu");

		var pressed = Stopwatch.StartNew();
		(await app.DriveAsync($"invoke {SelectChip}", cancellationToken)).ShouldBe($"invoked {SelectChip}");
		(await session.ReadXamlSelectionAsync(cancellationToken)).Mode.ShouldBe("idle", "a countdown captures nothing: the mode stays idle while it runs");

		var armed = await WaitForModeAsync(session, "select", TimeSpan.FromSeconds(8), cancellationToken);
		armed.Mode.ShouldBe("select", $"select arms when the countdown runs out; got: {armed.Detail}");
		pressed.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(2.5), "select arms at the end of the delay, not at once");

		(await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: false, cancellationToken)).Mode.ShouldBe("idle");

		(await app.DriveAsync($"invoke {SelectChip}", cancellationToken)).ShouldBe($"invoked {SelectChip}");
		await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);

		// Idle just before the cancelling press: a Select that armed at once would be toggled off by that press and
		// read idle at the end too, so only this read tells a running countdown from a broken one.
		(await session.ReadXamlSelectionAsync(cancellationToken)).Mode.ShouldBe("idle", "half a second into a 3-second countdown, Select is not armed yet");
		(await app.DriveAsync($"invoke {SelectChip}", cancellationToken)).ShouldBe($"invoked {SelectChip}", "Select is the way out of its own countdown");
		await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken);
		(await session.ReadXamlSelectionAsync(cancellationToken)).Mode.ShouldBe("idle", "a cancelled countdown arms nothing");
	}

	/// <summary>
	/// With nothing picked and the lens off there is nothing to ask about, and the Ask chip is disabled. Once an
	/// element is picked, pressing Ask leaves a question about it that the host collects: the element's handle and
	/// the sentence the Inspector's note opens with. A second press is a new question, numbered after the first.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Ask_chip_leaves_a_question_about_the_pick_that_the_host_collects()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: false, cancellationToken);
		var session = app.Session;
		await app.WaitForToolbarAsync(cancellationToken);

		(await app.DriveAsync($"enabled {AskChip}", cancellationToken)).ShouldBe("enabled false", "with nothing picked there is nothing to ask about");

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var pane = tree.Nodes.Single(node => node.Name == "Pane");
		(await session.SelectXamlElementAsync(pane.Handle, cancellationToken)).Selected.ShouldBeTrue();

		var invoked = await WaitForDriveAsync(app, $"invoke {AskChip}", $"invoked {AskChip}", cancellationToken);
		invoked.ShouldBe($"invoked {AskChip}", "a pick is something to ask about");

		var ask = await WaitForAskAsync(session, after: 0, cancellationToken);
		ask.ShouldNotBeNull("the host collects the press within a few seconds");
		ask!.Kind.ShouldBe("element");
		ask.Readable.ShouldBe("the element Border · Pane picked in the app");
		ask.Element.ShouldBe(pane.Handle);
		ask.Colour.ShouldBeNull();

		(await app.DriveAsync($"invoke {AskChip}", cancellationToken)).ShouldBe($"invoked {AskChip}");
		var again = await WaitForAskAsync(session, after: ask.Sequence, cancellationToken);
		again.ShouldNotBeNull("a second press is a second question");
		again!.Sequence.ShouldBeGreaterThan(ask.Sequence);
	}

	/// <summary>
	/// Magnify's Scale puts a scale transform on the app's own content while it is on, about the real pointer, and
	/// leaving it puts the content back exactly as it was. The probe's content has a transform of its own and an
	/// origin bound to its <c>Tag</c>: both have to come back, and the origin has to come back as the binding rather
	/// than a copy of its value, which only a change to the <c>Tag</c> afterwards can tell apart.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Magnify_scale_transforms_the_app_content_and_puts_it_back()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: true, cancellationToken);
		var session = app.Session;
		await app.WaitForToolbarAsync(cancellationToken);

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var root = tree.Nodes.Single(node => node.Name == "RootGrid");
		var transform = await PropertyAsync(session, root.Handle, "RenderTransform", cancellationToken);
		var origin = await PropertyAsync(session, root.Handle, "RenderTransformOrigin", cancellationToken);
		transform.ShouldNotBeNull("the probe's content has a transform of its own");
		transform!.ValueType.ShouldBe("System.Windows.Media.TranslateTransform");
		origin.ShouldNotBeNull("the probe's content has an origin of its own");
		origin!.Value.ShouldBe("0.25,0.75");

		var pane = await app.LayoutOfAsync("Pane", cancellationToken);
		var x = pane[0] + (pane[2] / 3);
		var y = pane[1] + (pane[3] / 2);
		app.MakeClickable(x, y);

		(await app.DriveAsync($"name {ScaleChip}", cancellationToken)).ShouldBe("missing", "the zoom row is hidden until Magnify is on");
		(await app.DriveAsync($"invoke {MagnifyChip}", cancellationToken)).ShouldBe($"invoked {MagnifyChip}");
		(await WaitForDriveAsync(app, $"invoke {ScaleChip}", $"invoked {ScaleChip}", cancellationToken)).ShouldBe($"invoked {ScaleChip}", "Magnify shows its row");

		// Moves, as a person's pointer arrives, so the scale's origin follows it.
		RealPointer.MoveTo(x - 3, y);
		await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
		RealPointer.MoveTo(x, y);
		await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);

		var scaled = await PropertyAsync(session, root.Handle, "RenderTransform", cancellationToken);
		scaled.ShouldNotBeNull("Scale puts a transform on the app's content");
		scaled!.Provenance.ShouldBe("Local");
		scaled.ValueType.ShouldBe("System.Windows.Media.ScaleTransform");
		var moved = await PropertyAsync(session, root.Handle, "RenderTransformOrigin", cancellationToken);
		moved.ShouldNotBeNull();
		moved!.Value.ShouldNotBe(origin.Value, "the scale grows about the pointer, so the origin moves to it");

		(await app.DriveAsync($"invoke {MagnifyChip}", cancellationToken)).ShouldBe($"invoked {MagnifyChip}");

		var restored = await PropertyAsync(session, root.Handle, "RenderTransform", cancellationToken);
		restored.ShouldNotBeNull("turning Magnify off puts the app's own transform back");
		restored!.ValueType.ShouldBe(transform.ValueType, $"turning Magnify off puts the content back as it was; found {restored.Value}");
		restored.Provenance.ShouldBe(transform.Provenance);
		var back = await PropertyAsync(session, root.Handle, "RenderTransformOrigin", cancellationToken);
		back.ShouldNotBeNull();
		back!.Value.ShouldBe(origin.Value, "the origin comes back as it was");
		back.Provenance.ShouldBe(origin.Provenance);

		var oldXaml = File.ReadAllText(Path.Combine(TestToolchain.RepositoryRoot(), "tests", "apps", "wpf", "MainWindow.xaml"));
		oldXaml.ShouldContain("Tag=\"0.25,0.75\"", Case.Sensitive, "the probe's root holds the Tag its origin is bound to");
		var newXaml = oldXaml.Replace("Tag=\"0.25,0.75\"", "Tag=\"0.5,0.5\"", StringComparison.Ordinal);
		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var following = await PropertyAsync(session, root.Handle, "RenderTransformOrigin", cancellationToken);
		following.ShouldNotBeNull();
		following!.Value.ShouldBe("0.5,0.5", "the origin is bound again rather than left as a copy, so it follows the Tag");
	}

	/// <summary>
	/// The pixel lens reads the colour of the pixel under the real pointer, and Ask sends that colour, with the
	/// sentence naming it and where it was read. The probe's Pane is a solid <c>#FF202830</c> inside its padding.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Pixel_lens_reads_the_colour_under_the_pointer_and_ask_sends_it()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: true, cancellationToken);
		var session = app.Session;
		await app.WaitForToolbarAsync(cancellationToken);

		var pane = await app.LayoutOfAsync("Pane", cancellationToken);
		var x = pane[0] + 8;
		var y = pane[1] + (pane[3] / 2);
		app.MakeClickable(x, y);

		(await app.DriveAsync($"invoke {MagnifyChip}", cancellationToken)).ShouldBe($"invoked {MagnifyChip}", "the chip turns the lens on");

		// Moves, as a person's pointer arrives, so the lens follows to the point and reads it.
		RealPointer.MoveTo(x - 3, y);
		await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
		RealPointer.MoveTo(x, y);
		await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken);

		(await WaitForDriveAsync(app, $"invoke {AskChip}", $"invoked {AskChip}", cancellationToken)).ShouldBe($"invoked {AskChip}", "the lens is something to ask about");

		var ask = await WaitForAskAsync(session, after: 0, cancellationToken);
		ask.ShouldNotBeNull("the host collects the press within a few seconds");
		ask!.Kind.ShouldBe("colour", $"with the lens on, Ask is about its colour; got: {ask.Readable}");
		ask.Colour.ShouldBe("#202830", $"the lens reads the Pane's background under the pointer; got: {ask.Readable}");
		ask.Readable.ShouldStartWith("the colour #202830 under the pixel lens, at ");
		ask.Readable.ShouldEndWith(" in the app's window");

		(await app.DriveAsync($"invoke {MagnifyChip}", cancellationToken)).ShouldBe($"invoked {MagnifyChip}");
	}

	/// <summary>
	/// In rulers mode with a measurement pinned, Ask is about the measurement before anything else: the anchor and
	/// the pinned element by handle, and the pinned words. The anchor is the Pane, picked by handle; the pin is a
	/// real click on the templated button.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Ask_chip_asks_about_a_pinned_measurement_first()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(reportLayout: true, cancellationToken);
		var session = app.Session;
		await app.WaitForToolbarAsync(cancellationToken);

		var templated = await app.LayoutOfAsync("Templated", cancellationToken);
		var x = templated[0] + (templated[2] / 2);
		var y = templated[1] + (templated[3] / 2);
		app.MakeClickable(x, y);

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var pane = tree.Nodes.Single(node => node.Name == "Pane");
		(await session.SelectXamlElementAsync(pane.Handle, cancellationToken)).Selected.ShouldBeTrue();
		(await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: true, cancellationToken, mode: "rulers")).Armed.ShouldBeTrue();

		RealPointer.MoveTo(x - 2, y - 2);
		await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
		RealPointer.MoveTo(x, y);
		await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken);
		if (!RealPointer.Click()) MachineLimit.Reached("Windows took no input from SendInput: the desktop is locked or not interactive.");
		await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);

		(await WaitForDriveAsync(app, $"invoke {AskChip}", $"invoked {AskChip}", cancellationToken)).ShouldBe($"invoked {AskChip}");

		var ask = await WaitForAskAsync(session, after: 0, cancellationToken);
		ask.ShouldNotBeNull("the host collects the press within a few seconds");
		ask!.Kind.ShouldBe("measurement", $"a pinned measurement comes first; got: {ask.Readable}");
		ask.Element.ShouldBe(pane.Handle, "the measurement's element is its anchor, the pick");
		ask.OtherElement.ShouldNotBeNull();
		ask.OtherElement!.Value.ShouldNotBe(pane.Handle);
		ask.Readable.ShouldStartWith("the measurement from Border · Pane to ");

		(await session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, arm: false, cancellationToken)).Mode.ShouldBe("idle");
	}

	private static async Task<LiveXamlSelection> WaitForModeAsync(LiveAppSession session, string mode, TimeSpan bound, CancellationToken cancellationToken)
	{
		var deadline = DateTime.UtcNow + bound;
		var selection = await session.ReadXamlSelectionAsync(cancellationToken);
		while (selection.Mode != mode && DateTime.UtcNow < deadline)
		{
			await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
			selection = await session.ReadXamlSelectionAsync(cancellationToken);
		}

		return selection;
	}

	/// <summary>The newest press the host has collected with a sequence after <paramref name="after"/>, or null when none arrives in ten seconds.</summary>
	private static async Task<LiveXamlAsk?> WaitForAskAsync(LiveAppSession session, long after, CancellationToken cancellationToken)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
		while (DateTime.UtcNow < deadline)
		{
			await session.RefreshInfoAsync(cancellationToken);
			if (session.Describe().XamlAsk is { } ask && ask.Sequence > after) return ask;

			await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
		}

		return null;
	}

	/// <summary>Sends <paramref name="command"/> until it answers <paramref name="expected"/>, for a chip whose state follows a change on the app's UI thread.</summary>
	private static async Task<string> WaitForDriveAsync(AttachedApp app, string command, string expected, CancellationToken cancellationToken)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
		var answer = await app.DriveAsync(command, cancellationToken);
		while (answer != expected && DateTime.UtcNow < deadline)
		{
			await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
			answer = await app.DriveAsync(command, cancellationToken);
		}

		return answer;
	}

	/// <summary>The property <paramref name="name"/> set on <paramref name="handle"/> other than by default, or null where it is not.</summary>
	private static async Task<LiveXamlProperty?> PropertyAsync(LiveAppSession session, ulong handle, string name, CancellationToken cancellationToken)
	{
		var properties = await session.ReadXamlPropertiesAsync(handle, includeDefaults: false, cancellationToken);
		(properties.Detail is null).ShouldBeTrue($"expected properties, got detail: {properties.Detail}");
		return properties.Properties.FirstOrDefault(property => property.Name == name);
	}

	private async Task<AttachedApp> AttachedAppAsync(bool reportLayout, CancellationToken cancellationToken)
	{
		var executable = await wpf.TakeAsync(cancellationToken);

		var start = new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(executable),
			RedirectStandardOutput = true,
			RedirectStandardInput = true,
		};
		start.ArgumentList.Add("--drive-toolbar");
		if (reportLayout) start.ArgumentList.Add("--report-layout");

		var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
		var layout = new ConcurrentDictionary<string, int[]>(StringComparer.Ordinal);
		var answers = Channel.CreateUnbounded<string>();
		child.OutputDataReceived += (_, line) =>
		{
			if (line.Data is not { } data) return;

			var fields = data.Split(' ');
			if (fields.Length == 6 && fields[0] == "layout")
			{
				layout[fields[1]] = [.. fields.Skip(2).Select(field => int.Parse(field, CultureInfo.InvariantCulture))];
				return;
			}

			answers.Writer.TryWrite(data);
		};
		child.BeginOutputReadLine();

		try
		{
			await WaitForWindowAsync(child, cancellationToken);
			var manager = CreateManager();
			var session = await manager.StartAsync(AttachTo(child.Id), cancellationToken);
			session.Describe().State.ShouldBe(LiveAppSessionState.Ready);
			return new AttachedApp(child, manager, session, layout, answers.Reader);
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
	private sealed class AttachedApp(
		Process child,
		LiveAppSessionManager manager,
		LiveAppSession session,
		ConcurrentDictionary<string, int[]> layout,
		ChannelReader<string> answers) : IAsyncDisposable
	{
		private readonly SemaphoreSlim _driving = new(1, 1);

		public LiveAppSession Session { get; } = session;

		/// <summary>Sends one command to the probe's toolbar driver and returns its one-line answer.</summary>
		public async Task<string> DriveAsync(string command, CancellationToken cancellationToken)
		{
			await _driving.WaitAsync(cancellationToken);
			try
			{
				await child.StandardInput.WriteLineAsync(command.AsMemory(), cancellationToken);
				await child.StandardInput.FlushAsync(cancellationToken);

				using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				bound.CancelAfter(TimeSpan.FromSeconds(30));
				return await answers.ReadAsync(bound.Token);
			}
			finally
			{
				_driving.Release();
			}
		}

		/// <summary>Waits for the tap's toolbar to be up in the probe: the attach puts it up, on the app's UI thread, after it answers.</summary>
		public async Task WaitForToolbarAsync(CancellationToken cancellationToken)
		{
			var windows = await TapWindows.WaitForAsync(child.Id, TapWindows.WpfToolbarTitle, TimeSpan.FromSeconds(20), cancellationToken);
			windows.ShouldNotBeEmpty("the attach puts the WPF toolbar up over the probe");

			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
			var answer = await DriveAsync($"name {DelayChip}", cancellationToken);
			while (answer == "missing" && DateTime.UtcNow < deadline)
			{
				await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
				answer = await DriveAsync($"name {DelayChip}", cancellationToken);
			}

			answer.ShouldStartWith("name ", Case.Sensitive, "UI Automation finds the toolbar's chips");
		}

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

		/// <summary>Brings the probe to the front and checks its own window is what is under the point, so the pointer this precedes is over the probe.</summary>
		public void MakeClickable(int x, int y)
		{
			child.Refresh();
			var window = child.MainWindowHandle;
			RealPointer.BringToFront(window);

			var under = RealPointer.WindowAt(x, y);
			if (under != window)
			{
				MachineLimit.Reached($"Another window covers the WPF probe at {x},{y} on this desktop, so the pointer there would not be over it.");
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
				_driving.Dispose();
			}
		}
	}
}

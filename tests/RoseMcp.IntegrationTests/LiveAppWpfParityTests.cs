using System.Diagnostics;

using RoseMcp.Broker;
using RoseMcp.Contracts;
using RoseMcp.TestSupport;

using static RoseMcp.IntegrationTests.ProbeTargetSession;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// The UWP and WinUI live-app tests that no other WPF class mirrors: the debugger half on a WPF probe, the channel
/// the reads take, the bounds on the way in, two calls at once, a stopped target, a template resource, and the
/// self-report. Each asserts what its native counterpart asserts, retargeted where WPF's way in differs -- a startup
/// hook applied over the runtime's diagnostics pipe rather than an injection through the framework's endpoint.
/// <para>
/// Each test starts an app of its own, as every WPF class does: a WPF probe starts in about a second, and several of
/// these change app-wide state -- a breakpoint, a shortened bound -- that a shared app would hand on.
/// </para>
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfParityTests(WpfProbeApp wpf)
{
	/// <summary>
	/// The WPF probe launched under the debugger: Ready, the one startup exception its <c>OnStartup</c> throws, which
	/// only a debugger present from the start sees, and the exception every tick throws. Then the tree the launched
	/// app serves, rooted at a named element, carries that element's descendants and not its parent -- the address
	/// grammar is computed from the live tree, and the live tree is the half that differs between the frameworks.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Launches_and_debugs_the_wpf_probe_from_its_startup_and_reads_a_rooted_tree()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var executable = await wpf.TakeAsync(cancellationToken);

		await using var manager = CreateManager();
		var session = await manager.StartAsync(
			new LiveAppTarget
			{
				Kind = LiveAppTargetKind.LaunchExecutable,
				ExecutablePath = executable,
				Description = "wpf probe (debug)",
			},
			cancellationToken);

		var summary = session.Describe();
		var pid = summary.TargetProcessId;
		try
		{
			summary.State.ShouldBe(LiveAppSessionState.Ready, $"expected Ready, got {summary.State}: {summary.Detail} (arch {summary.Architecture})");

			var startup = await WaitForEventAsync(session, entry => IsException(entry, "RoseWpfStartupException"), cancellationToken);
			startup.ShouldNotBeNull("the probe throws once in OnStartup, and a launch is attached before it");

			var tick = await WaitForEventAsync(session, entry => IsException(entry, "RoseWpfProbeException"), cancellationToken);
			tick.ShouldNotBeNull();

			var tree = await ReadTreeWhenUpAsync(session, cancellationToken);
			foreach (var name in new[] { "RootGrid", "Panel", "Pane", "Counter", "Caption" })
			{
				tree.Nodes.ShouldContain(node => node.Name == name);
			}

			var panelSubtree = await session.ReadXamlTreeAsync("Panel", offset: 0, limit: 0, cancellationToken);
			panelSubtree.Nodes.ShouldContain(node => node.Name == "Panel");
			panelSubtree.Nodes.ShouldContain(node => node.Name == "Caption");
			panelSubtree.Nodes.ShouldNotContain(node => node.Name == "RootGrid");
		}
		finally
		{
			(await manager.CloseAsync(session.SessionId, cancellationToken)).ShouldBeTrue();
			if (pid is { } id) EndIfRunning(id);
		}
	}

	/// <summary>
	/// Every read of a session, the first included, is a message on the tap's pipe: the startup hook and the endpoint
	/// only bring the tap in, and carry no request of their own. The two reads answer the same tree, which is what
	/// would make a silent pipe invisible to every test that asserts only the tree.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task The_second_xaml_read_of_a_session_is_served_over_the_pipe()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken);

		var first = await app.Session.ReadXamlTreeAsync(cancellationToken);
		(first.Detail is null).ShouldBeTrue($"expected a tree, got detail: {first.Detail}");
		first.Channel.ShouldBe("pipe");

		var second = await app.Session.ReadXamlTreeAsync(cancellationToken);
		(second.Detail is null).ShouldBeTrue($"expected a tree, got detail: {second.Detail}");
		second.Channel.ShouldBe("pipe");

		second.Nodes.ShouldContain(node => node.Name == "RootGrid");
		Stable(second).ShouldBe(Stable(first));
	}

	/// <summary>
	/// The wait on the way in is bounded, and the sentence that comes back names the channel that ran out and how long
	/// it was given: on WPF the first wait is the runtime's diagnostics pipe answering the request to apply the startup
	/// hook, which a target the debugger holds or one wedged below managed code never answers.
	/// <para>
	/// Driven by a bound of zero, as the WinUI test drives its injection bound, with the session's own background load
	/// of the toolbar turned off so the read below is the only thing that tries to get in.
	/// </para>
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Bounds_the_wait_on_the_startup_hook_and_names_the_channel()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var executable = await wpf.TakeAsync(cancellationToken);

		using var child = StartProcess(executable);
		try
		{
			await WaitForWindowAsync(child, cancellationToken);

			// Process-wide, and safe because the live-app key this test holds is the only gate a live-app host starts under.
			using var shortened = new EnvironmentVariable("ROSEMCP_XAML_TIMEOUT_SECONDS", "0");
			await using var manager = CreateManager(configure: options => options.AttachesUiTooling = false);

			var session = await manager.StartAsync(AttachTo(child.Id), cancellationToken);
			var tree = await session.ReadXamlTreeAsync(cancellationToken);

			tree.Nodes.ShouldBeEmpty();
			tree.Detail.ShouldNotBeNull();
			tree.Detail.ShouldContain("diagnostics pipe", Case.Sensitive);
			tree.Detail.ShouldContain("startup hook", Case.Sensitive);
			tree.Detail.ShouldContain("timed out after", Case.Sensitive);

			(await manager.CloseAsync(session.SessionId, cancellationToken)).ShouldBeTrue();
			child.HasExited.ShouldBeFalse("a read that gave up leaves the app running");
		}
		finally
		{
			if (!child.HasExited) child.Kill(entireProcessTree: true);
		}
	}

	/// <summary>
	/// An app started with the runtime's diagnostics pipe turned off cannot take the startup hook, and the answer says
	/// that and names the variables that do it, rather than spending the bound and reporting a timeout. The debugger
	/// attaches all the same: its transport is not the diagnostics pipe.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Says_why_the_tap_cannot_get_into_an_app_with_no_diagnostics_pipe()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var executable = await wpf.TakeAsync(cancellationToken);

		var start = new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(executable),
		};
		start.Environment["DOTNET_EnableDiagnostics_IPC"] = "0";

		using var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
		try
		{
			await WaitForWindowAsync(child, cancellationToken);
			await using var manager = CreateManager(configure: options => options.AttachesUiTooling = false);

			var session = await manager.StartAsync(AttachTo(child.Id), cancellationToken);
			session.Describe().State.ShouldBe(LiveAppSessionState.Ready, "the debugger does not need the diagnostics pipe");

			var refused = Stopwatch.StartNew();
			var tree = await session.ReadXamlTreeAsync(cancellationToken);
			refused.Stop();

			tree.Nodes.ShouldBeEmpty();
			tree.Detail.ShouldNotBeNull();
			tree.Detail.ShouldContain("has no diagnostics pipe", Case.Sensitive);
			tree.Detail.ShouldContain("DOTNET_EnableDiagnostics_IPC=0", Case.Sensitive);
			refused.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5), "a pipe that does not exist is said at once, not waited for");

			(await manager.CloseAsync(session.SessionId, cancellationToken)).ShouldBeTrue();
		}
		finally
		{
			if (!child.HasExited) child.Kill(entireProcessTree: true);
		}
	}

	/// <summary>
	/// Two XAML calls in flight together both answer correctly, five times over: two tree reads, then a tree read
	/// paired with a properties read, which want different things of the one pipe. A truncated tree reported as
	/// success would hand out handles for a tree that is not there, so the stable elements are counted every time.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Serves_two_xaml_calls_in_flight_together()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken);
		var session = app.Session;

		var alone = await session.ReadXamlTreeAsync(cancellationToken);
		(alone.Detail is null).ShouldBeTrue($"expected a tree, got detail: {alone.Detail}");
		var expected = Stable(alone);
		expected.ShouldBeGreaterThan(1);
		var caption = alone.Nodes.First(node => node.Name == "Caption");

		for (var attempt = 0; attempt < 5; attempt++)
		{
			var trees = await Task.WhenAll(session.ReadXamlTreeAsync(cancellationToken), session.ReadXamlTreeAsync(cancellationToken));
			foreach (var tree in trees)
			{
				(tree.Detail is null).ShouldBeTrue($"attempt {attempt}: expected a tree, got detail: {tree.Detail}");
				Stable(tree).ShouldBe(expected);
			}
		}

		for (var attempt = 0; attempt < 5; attempt++)
		{
			var treeTask = session.ReadXamlTreeAsync(cancellationToken);
			var propertiesTask = session.ReadXamlPropertiesAsync(caption.Handle, includeDefaults: false, cancellationToken);
			var tree = await treeTask;
			var properties = await propertiesTask;

			(tree.Detail is null).ShouldBeTrue($"attempt {attempt}: expected a tree, got detail: {tree.Detail}");
			Stable(tree).ShouldBe(expected);

			(properties.Detail is null).ShouldBeTrue($"attempt {attempt}: expected properties, got detail: {properties.Detail}");
			properties.Handle.ShouldBe(caption.Handle);
			properties.Properties.ShouldContain(property => property.Name == "Text");
		}
	}

	/// <summary>
	/// A XAML request against a target this session holds stopped is refused at once and by name, both before the tap
	/// is in and after. Before, it matters more on WPF than on the native stacks: the runtime does not answer the
	/// request to apply the startup hook until the app runs again, so an unguarded read would spend the whole bound and
	/// then blame the app. After, the answer is the last tree read, stamped with when, and saying why it is not fresh.
	/// Resumed, the same read works, both times.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Refuses_a_xaml_request_while_the_target_is_stopped()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var executable = await wpf.TakeAsync(cancellationToken);

		using var child = StartProcess(executable);
		try
		{
			await WaitForWindowAsync(child, cancellationToken);

			// No background toolbar load, so nothing has brought the tap in before the first stop.
			await using var manager = CreateManager(configure: options => options.AttachesUiTooling = false);
			var session = await manager.StartAsync(AttachTo(child.Id), cancellationToken);
			session.Describe().State.ShouldBe(LiveAppSessionState.Ready);

			var beforeTheTap = await StopOnTickAsync(session, cancellationToken);
			var refused = Stopwatch.StartNew();
			var whileStopped = await session.ReadXamlTreeAsync(cancellationToken);
			refused.Stop();

			whileStopped.Nodes.ShouldBeEmpty("nothing was read before the stop, so there is no earlier tree to give");
			whileStopped.Detail.ShouldNotBeNull().ShouldContain("stopped", Case.Sensitive);
			refused.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5), $"expected an immediate refusal; took {refused.Elapsed.TotalSeconds:0.0}s");

			await ResumeAsync(session, beforeTheTap, cancellationToken);
			var afterResume = await session.ReadXamlTreeAsync(cancellationToken);
			(afterResume.Detail is null).ShouldBeTrue($"expected a tree once the target was resumed, got detail: {afterResume.Detail}");
			afterResume.Nodes.ShouldContain(node => node.Name == "Caption");

			var withTheTap = await StopOnTickAsync(session, cancellationToken);
			refused.Restart();
			var stale = await session.ReadXamlTreeAsync(cancellationToken);
			var properties = await session.ReadXamlPropertiesAsync(afterResume.Nodes.First(node => node.Name == "Caption").Handle, includeDefaults: false, cancellationToken);
			refused.Stop();

			stale.Detail.ShouldNotBeNull().ShouldContain("stopped", Case.Sensitive);
			stale.AsOfUtc.ShouldNotBeNull("a tree given while stopped says when it was read");
			stale.Nodes.ShouldContain(node => node.Name == "Caption");
			properties.Detail.ShouldNotBeNull().ShouldContain("stopped", Case.Sensitive);
			refused.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5), $"expected immediate refusals; took {refused.Elapsed.TotalSeconds:0.0}s");

			await ResumeAsync(session, withTheTap, cancellationToken);
			var again = await session.ReadXamlTreeAsync(cancellationToken);
			(again.Detail is null).ShouldBeTrue($"expected a tree once the target was resumed again, got detail: {again.Detail}");
			again.AsOfUtc.ShouldBeNull("a fresh read is not stamped as an old one");

			(await manager.CloseAsync(session.SessionId, cancellationToken)).ShouldBeTrue();
			child.HasExited.ShouldBeFalse();
		}
		finally
		{
			if (!child.HasExited) child.Kill(entireProcessTree: true);
		}
	}

	/// <summary>
	/// An edit inside a keyed template resource, a <c>DataTemplate</c> and a <c>ControlTemplate</c>, is not applied
	/// and is said: no result rows, and a note naming each key and its type. The refusal comes from the markup differ,
	/// so the markup is the probe's own with two templates added to its resources, passed as text rather than written
	/// to the probe's file.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Says_a_template_resource_cannot_be_rebuilt_live()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken);

		var probe = File.ReadAllText(Path.Combine(TestToolchain.RepositoryRoot(), "tests", "apps", "wpf", "MainWindow.xaml"));
		const string ResourcesEnd = "</Grid.Resources>";
		probe.ShouldContain(ResourcesEnd, Case.Sensitive);

		static string WithTemplates(string markup, string dataBackground, string controlBackground) => markup.Replace(
			ResourcesEnd,
			$"""
			<DataTemplate x:Key="ProbeItemTemplate"><Border Background="{dataBackground}" Padding="4"><TextBlock Text="{"{"}Binding{"}"}" /></Border></DataTemplate>
			<ControlTemplate x:Key="ProbeControlTemplate" TargetType="Button"><Border Background="{controlBackground}" Padding="4" /></ControlTemplate>
			{ResourcesEnd}
			""",
			StringComparison.Ordinal);

		var oldXaml = WithTemplates(probe, "#FF556677", "#FF667788");
		var newXaml = WithTemplates(probe, "#FF991122", "#FF223399");

		var applied = await app.Session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var reported = string.Join(" | ", applied.Results.Select(result => $"{result.Kind} '{result.Property}' on {result.Target}: {result.Status}"));
		applied.Results.Count.ShouldBe(0, $"a template resource has no live edit to report, and this reported: {reported}");

		var notes = string.Join(" | ", applied.Notes);
		foreach (var (key, type) in new[] { ("ProbeItemTemplate", "DataTemplate"), ("ProbeControlTemplate", "ControlTemplate") })
		{
			applied.Notes.Any(note => note.Contains(key, StringComparison.Ordinal) && note.Contains(type, StringComparison.Ordinal))
				.ShouldBeTrue($"a note has to name {key} and say it is a {type}; notes were: {notes}");
		}
	}

	/// <summary>
	/// What a session says about itself over a WPF app, read the way an operator view reads it: running, the stack
	/// named as WPF with the modules that decided it, and, once a read has brought the tap in, a provider resident on
	/// its pipe. The heartbeat is the probe's own ticking.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task The_self_report_names_wpf_a_resident_tap_and_the_heartbeat()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken);
		var session = app.Session;

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(tree.Detail is null).ShouldBeTrue($"expected a tree, got detail: {tree.Detail}");

		var summary = await WaitForSummaryAsync(
			session,
			described => described.InfoAge is not null && described.XamlProvider == LiveXamlProvider.Resident,
			cancellationToken);
		summary.ShouldNotBeNull($"the self-report never named a resident provider; last: {session.Describe().XamlProvider}");

		summary!.State.ShouldBe(LiveAppSessionState.Ready);
		summary.Execution.ShouldBe(LiveExecutionState.Running);
		summary.Stop.ShouldBeNull();
		summary.XamlStack.ShouldBe(XamlStack.Wpf);
		summary.XamlStackReason.ShouldNotBeNullOrWhiteSpace();
		summary.HostLogPath.ShouldNotBeNull().ShouldEndWith(".log", Case.Sensitive);

		var heartbeat = await WaitForSummaryAsync(session, described => described.LastEventAge is not null, cancellationToken);
		heartbeat.ShouldNotBeNull();
		heartbeat!.LastEventAge.ShouldNotBeNull().ShouldBeLessThan(TimeSpan.FromSeconds(30));
	}

	private static bool IsException(LiveDebugEvent entry, string type) =>
		entry.Kind == LiveDebugEventKind.ExceptionFirstChance && (entry.ExceptionType?.Contains(type, StringComparison.Ordinal) ?? false);

	/// <summary>
	/// The elements that do not come and go: the probe's Transient border and its caption leave the tree and come back
	/// on a cycle, so a whole-tree count compared across reads is a coin flip against that window.
	/// </summary>
	private static int Stable(LiveXamlTree tree) => tree.Nodes.Count(node => node.Name is not ("Transient" or "TransientCaption"));

	/// <summary>
	/// The tree of a launched app, read once WPF answers: until the app has loaded WPF and opened its window the tap
	/// cannot get in, and the answer is a detail rather than a tree.
	/// </summary>
	private static async Task<LiveXamlTree> ReadTreeWhenUpAsync(LiveAppSession session, CancellationToken cancellationToken)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
		while (true)
		{
			var tree = await session.ReadXamlTreeAsync(cancellationToken);
			if (tree.Detail is null && tree.Nodes.Any(node => node.Name == "Caption")) return tree;
			if (DateTime.UtcNow > deadline) throw new ShouldAssertException($"The launched app never served its tree; last detail: {tree.Detail}");

			await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
		}
	}

	/// <summary>Stops the target in its timer's tick, which the probe runs forever, and returns the breakpoint.</summary>
	private static async Task<string> StopOnTickAsync(LiveAppSession session, CancellationToken cancellationToken)
	{
		var breakpoint = await session.SetBreakpointAsync(
			"Rose.ProbeApp.Wpf!Rose.ProbeApp.Wpf.MainWindow.Tick",
			autoContinueSeconds: null,
			condition: null,
			cancellationToken);
		breakpoint.Bound.ShouldBeTrue($"the breakpoint should bind against the loaded module; detail: {breakpoint.Detail}");

		var stop = await WaitForEventAsync(
			session,
			entry => entry.Kind == LiveDebugEventKind.BreakpointHit && entry.Message.Contains("stopped"),
			cancellationToken,
			startCursor: breakpoint.Cursor);
		stop.ShouldNotBeNull("the tick runs every half second, so its breakpoint is hit");

		return breakpoint.Id;
	}

	private static async Task ResumeAsync(LiveAppSession session, string breakpoint, CancellationToken cancellationToken)
	{
		await session.RemoveBreakpointAsync(breakpoint, cancellationToken);
		(await session.ContinueAsync(cancellationToken)).ShouldBeTrue();
	}

	private static async Task<LiveAppSessionSummary?> WaitForSummaryAsync(
		LiveAppSession session,
		Func<LiveAppSessionSummary, bool> match,
		CancellationToken cancellationToken)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
		while (DateTime.UtcNow < deadline)
		{
			var summary = session.Describe();
			if (match(summary)) return summary;

			await Task.Delay(200, cancellationToken);
		}

		return null;
	}

	/// <summary>A probe of this test's own, attached to by a manager of its own; both go when it is disposed.</summary>
	private async Task<AttachedApp> AttachedAsync(CancellationToken cancellationToken)
	{
		var executable = await wpf.TakeAsync(cancellationToken);
		var child = StartProcess(executable);
		LiveAppSessionManager? manager = null;
		try
		{
			await WaitForWindowAsync(child, cancellationToken);
			manager = CreateManager();
			var session = await manager.StartAsync(AttachTo(child.Id), cancellationToken);
			session.Describe().State.ShouldBe(LiveAppSessionState.Ready);

			return new AttachedApp(child, manager, session);
		}
		catch
		{
			if (manager is not null) await manager.DisposeAsync();
			if (!child.HasExited) child.Kill(entireProcessTree: true);
			child.Dispose();
			throw;
		}
	}

	private static void EndIfRunning(int pid)
	{
		try
		{
			using var process = Process.GetProcessById(pid);
			if (!process.HasExited) process.Kill(entireProcessTree: true);
		}
		catch (ArgumentException)
		{
			// Already gone, which is what closing a launched session does.
		}
	}

	internal static async Task WaitForWindowAsync(Process child, CancellationToken cancellationToken)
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

	private sealed class AttachedApp(Process child, LiveAppSessionManager manager, LiveAppSession session) : IAsyncDisposable
	{
		public LiveAppSession Session { get; } = session;

		public async ValueTask DisposeAsync()
		{
			try
			{
				await manager.CloseAsync(Session.SessionId, CancellationToken.None);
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

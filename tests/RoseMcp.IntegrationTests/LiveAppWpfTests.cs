using System.Diagnostics;

using RoseMcp.Contracts;

using static RoseMcp.IntegrationTests.ProbeTargetSession;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// The live-app session against the WPF probe app: RoseMCP's WPF tap brought into a running .NET 8 app through a
/// startup hook the runtime applies, and the endpoint that hook starts.
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfTests(WpfProbeApp wpf)
{
	/// <summary>
	/// The route end to end on an app nothing prepared: attach, apply the hook, load the tap through its endpoint,
	/// hear it greet, and read the tree it serves. A second session over the same app finds the endpoint
	/// listening, applies nothing, and has the same tap start again and serve the tree again.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Loads_the_wpf_tap_into_an_attached_app_and_again_after_the_first_session_detached()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var executable = await wpf.TakeAsync(cancellationToken);

		using var child = StartProcess(executable);
		try
		{
			await WaitForWindowAsync(child, cancellationToken);
			var target = AttachTo(child.Id);

			var firstLogs = new RecordingLoggerFactory();
			await using (var first = CreateManager(firstLogs))
			{
				var session = await first.StartAsync(target, cancellationToken);
				session.Describe().State.ShouldBe(LiveAppSessionState.Ready);

				var tree = await session.ReadXamlTreeAsync(cancellationToken);
				(tree.Detail is null).ShouldBeTrue($"expected a tree, got detail: {tree.Detail}");
				tree.Nodes.ShouldContain(node => node.Name == "Caption");
				session.Describe().XamlStack.ShouldBe(XamlStack.Wpf);

				(await first.CloseAsync(session.SessionId, cancellationToken)).ShouldBeTrue();
				firstLogs.Lines.ShouldContain(line => line.Contains("Applied the WPF tap's startup hook", StringComparison.Ordinal));
				firstLogs.Lines.ShouldContain(line => line.Contains("released its diagnostics interfaces on detach", StringComparison.Ordinal));
			}

			var secondLogs = new RecordingLoggerFactory();
			await using var second = CreateManager(secondLogs);

			var again = await second.StartAsync(target, cancellationToken);
			var reread = await again.ReadXamlTreeAsync(cancellationToken);
			(reread.Detail is null).ShouldBeTrue($"expected a tree, got detail: {reread.Detail}");
			reread.Nodes.ShouldContain(node => node.Name == "Caption");

			secondLogs.Lines.ShouldContain(line => line.Contains("the startup hook is not applied again", StringComparison.Ordinal));
			secondLogs.Lines.ShouldContain(line => line.Contains("provider connected on", StringComparison.Ordinal));

			(await second.CloseAsync(again.SessionId, cancellationToken)).ShouldBeTrue();
			child.HasExited.ShouldBeFalse("the app outlives every session that inspected it");
		}
		finally
		{
			if (!child.HasExited) child.Kill(entireProcessTree: true);
		}
	}

	/// <summary>
	/// The tap puts one toolbar over the app, in a window of the app's own process owned by the app's window, and
	/// it never takes activation: the app's window stays the active one. A session ending leaves the toolbar up,
	/// and the next session finds it there rather than putting up a second.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Puts_one_toolbar_over_the_app_that_never_activates_and_stays_one_across_sessions()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var executable = await wpf.TakeAsync(cancellationToken);
		var bound = TimeSpan.FromSeconds(15);

		using var child = StartProcess(executable);
		try
		{
			await WaitForWindowAsync(child, cancellationToken);
			var appWindow = child.MainWindowHandle;
			var target = AttachTo(child.Id);

			await using (var first = CreateManager(new RecordingLoggerFactory()))
			{
				var appWasActive = TapWindows.Foreground() == appWindow;
				var session = await first.StartAsync(target, cancellationToken);
				session.Describe().State.ShouldBe(LiveAppSessionState.Ready);

				var toolbars = await TapWindows.WaitForAsync(child.Id, TapWindows.WpfToolbarTitle, bound, cancellationToken);
				toolbars.Count.ShouldBe(1, "the tap puts up exactly one toolbar");

				var toolbar = toolbars[0];
				TapWindows.RootOwner(toolbar).ShouldBe(appWindow, "the toolbar is owned, through the marks layer, by the app's window, which keeps it above the app");
				(TapWindows.ExtendedStyle(toolbar) & TapWindows.NoActivate).ShouldNotBe(0, "the toolbar is a window a click does not activate");
				TapWindows.Foreground().ShouldNotBe(toolbar, "putting the toolbar up does not activate it");
				if (appWasActive) TapWindows.Foreground().ShouldBe(appWindow, "the app's window stays the active one");

				(await first.CloseAsync(session.SessionId, cancellationToken)).ShouldBeTrue();
			}

			TapWindows.Titled(child.Id, TapWindows.WpfToolbarTitle).Count.ShouldBe(1, "the toolbar outlives the session that put it up");

			await using var second = CreateManager(new RecordingLoggerFactory());
			var again = await second.StartAsync(target, cancellationToken);

			// The second start queues its install on the app's UI thread and returns; give that time to have run before counting.
			await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
			TapWindows.Titled(child.Id, TapWindows.WpfToolbarTitle).Count.ShouldBe(1, "a later session finds the toolbar up and puts up no second one");

			(await second.CloseAsync(again.SessionId, cancellationToken)).ShouldBeTrue();
		}
		finally
		{
			if (!child.HasExited) child.Kill(entireProcessTree: true);
		}
	}

	/// <summary>
	/// The launch route: an app Rose starts under its debugger gets the tap the way an attached one does -- the
	/// startup hook applied once WPF and a window are up, and the toolbar there before any XAML call -- and,
	/// because Rose starts it with XAML source info on, every answer names the markup file and line: an element's
	/// declaration, and the style a styled value came from. The positions are read out of the probe's markup
	/// rather than written here, so an edit above an element moves the expectation with it.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Launches_the_wpf_probe_with_its_toolbar_up_and_names_where_its_markup_declared_each_value()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var executable = await wpf.TakeAsync(cancellationToken);

		var logs = new RecordingLoggerFactory();
		await using var manager = CreateManager(logs);
		var target = new LiveAppTarget
		{
			Kind = LiveAppTargetKind.LaunchExecutable,
			ExecutablePath = executable,
			Description = "wpf probe, launched",
		};

		var session = await manager.StartAsync(target, cancellationToken);
		var summary = session.Describe();
		summary.State.ShouldBe(LiveAppSessionState.Ready, $"expected Ready, got {summary.State}: {summary.Detail}");
		var pid = summary.TargetProcessId.ShouldNotBeNull();

		try
		{
			// No XAML call has been made: the toolbar comes up on a launch for the person at the app, as on an attach.
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
			while (!logs.Lines.Any(line => line.Contains("the in-app toolbar is up", StringComparison.Ordinal)))
			{
				if (DateTime.UtcNow > deadline)
				{
					throw new ShouldAssertException($"The tap never came up on its own after the launch. Log:{Environment.NewLine}{string.Join(Environment.NewLine, logs.Lines)}");
				}

				await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
			}

			logs.Lines.ShouldContain(line => line.Contains("Applied the WPF tap's startup hook", StringComparison.Ordinal));

			var tree = await session.ReadXamlTreeAsync(cancellationToken);
			(tree.Detail is null).ShouldBeTrue($"expected a tree, got detail: {tree.Detail}");
			session.Describe().XamlStack.ShouldBe(XamlStack.Wpf);
			var caption = tree.Nodes.Single(node => node.Name == "Caption");
			var styled = tree.Nodes.Single(node => node.Name == "Styled");

			var captionProperties = await session.ReadXamlPropertiesAsync(caption.Handle, includeDefaults: false, cancellationToken);
			(captionProperties.Detail is null).ShouldBeTrue($"expected properties, got detail: {captionProperties.Detail}");
			captionProperties.SourceFile.ShouldNotBeNull("a launched app loads its markup with source info on, so the element's declaration is known")
				.ShouldEndWith("mainwindow.xaml", Case.Insensitive);
			captionProperties.SourceLine.ShouldBe(MarkupLineOf("x:Name=\"Caption\""));

			// A value the element set itself still claims no position of its own: the element row carries it.
			foreach (var property in captionProperties.Properties.Where(property => property.Provenance == "Local"))
			{
				property.SourceFile.ShouldBeNull();
			}

			var styledProperties = await session.ReadXamlPropertiesAsync(styled.Handle, includeDefaults: false, cancellationToken);
			(styledProperties.Detail is null).ShouldBeTrue($"expected properties, got detail: {styledProperties.Detail}");
			var fontStyle = styledProperties.Properties.Single(property => property.Name == "FontStyle");
			fontStyle.Provenance.ShouldBe("Style");
			fontStyle.Value.ShouldBe("Italic");
			fontStyle.SourceFile.ShouldNotBeNull("a style's value names the style it came from").ShouldEndWith("mainwindow.xaml", Case.Insensitive);
			fontStyle.SourceLine.ShouldBe(MarkupLineOf("x:Key=\"ProbeStyle\""));
		}
		finally
		{
			(await manager.CloseAsync(session.SessionId, cancellationToken)).ShouldBeTrue();
			EndIfRunning(pid);
		}
	}

	private static int MarkupLineOf(string declaration)
	{
		var markup = File.ReadAllLines(Path.Combine(TestToolchain.RepositoryRoot(), "tests", "apps", "wpf", "MainWindow.xaml"));
		for (var line = 0; line < markup.Length; line++)
		{
			if (markup[line].Contains(declaration, StringComparison.Ordinal)) return line + 1;
		}

		throw new InvalidOperationException($"The WPF probe's markup holds no {declaration}.");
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
}

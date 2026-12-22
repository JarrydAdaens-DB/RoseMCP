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

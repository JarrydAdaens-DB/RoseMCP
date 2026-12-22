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

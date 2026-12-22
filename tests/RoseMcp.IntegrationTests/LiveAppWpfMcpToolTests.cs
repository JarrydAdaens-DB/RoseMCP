using System.Text.Json;

using RoseMcp.Contracts;

using static RoseMcp.IntegrationTests.ProbeTargetSession;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// The XAML tools driven the way an agent drives them: a real <c>RoseMcp.Server</c> over stdio, each call a
/// <c>tools/call</c> frame by the tool's public name and arguments, against a WPF probe. Every other live-app test
/// calls the session in process, so this is the one that proves the tool layer -- argument names, element
/// resolution by <c>#name</c>, the structured result -- reaches a WPF app at all.
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfMcpToolTests(WpfProbeApp wpf)
{
	/// <summary>
	/// Attach, read the tree, read an element's properties by name, live-edit its text from markup and read the edit
	/// back, select an element by name, read the selection, deselect, and detach leaving the app running.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task An_agent_reads_edits_and_selects_in_a_wpf_app_through_the_xaml_tools()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var executable = await wpf.TakeAsync(cancellationToken);

		using var child = StartProcess(executable);
		using var server = RoseServerProcess.Start();
		try
		{
			await LiveAppWpfParityTests.WaitForWindowAsync(child, cancellationToken);
			await server.InitializeAsync(cancellationToken);

			var attached = await CallAsync<LiveAppSessionSummary>(
				server, ToolNames.DebugAttach, new { processId = child.Id, showInspector = "Never" }, cancellationToken);
			attached.State.ShouldBe(LiveAppSessionState.Ready, $"expected Ready, got {attached.State}: {attached.Detail}");
			var sessionId = attached.SessionId;

			var tree = await CallAsync<LiveXamlTree>(server, ToolNames.XamlTree, new { sessionId }, cancellationToken);
			(tree.Detail is null).ShouldBeTrue($"expected a tree, got detail: {tree.Detail}");
			tree.Nodes.ShouldContain(node => node.Name == "Caption");
			tree.Nodes.ShouldNotContain(node => node.Name == "__RoseMcpOverlay");

			var properties = await CallAsync<LiveXamlProperties>(
				server, ToolNames.XamlProperties, new { sessionId, element = "#Caption" }, cancellationToken);
			(properties.Detail is null).ShouldBeTrue($"expected properties, got detail: {properties.Detail}");
			properties.Handle.ShouldBe(tree.Nodes.Single(node => node.Name == "Caption").Handle);
			properties.Properties.Single(property => property.Name == "Text").Value.ShouldBe("Rose WPF Probe");

			var oldXaml = await File.ReadAllTextAsync(
				Path.Combine(TestToolchain.RepositoryRoot(), "tests", "apps", "wpf", "MainWindow.xaml"), cancellationToken);
			var newXaml = oldXaml.Replace("Text=\"Rose WPF Probe\"", "Text=\"edited by an agent\"", StringComparison.Ordinal);
			newXaml.ShouldNotBe(oldXaml);

			var applied = await CallAsync<LiveXamlApplyResult>(server, ToolNames.XamlApply, new { sessionId, oldXaml, newXaml }, cancellationToken);
			(applied.Detail is null).ShouldBeTrue($"expected the edit to apply, got detail: {applied.Detail}");
			applied.Applied.ShouldBe(1);

			var reread = await CallAsync<LiveXamlProperties>(
				server, ToolNames.XamlProperties, new { sessionId, element = "#Caption" }, cancellationToken);
			reread.Properties.Single(property => property.Name == "Text").Value.ShouldBe("edited by an agent");

			var selected = await CallAsync<LiveXamlSelection>(server, ToolNames.XamlSelectElement, new { sessionId, element = "#Pane" }, cancellationToken);
			selected.Selected.ShouldBeTrue($"expected a selection; got: {selected.Detail}");
			selected.Name.ShouldBe("Pane");
			selected.Address.ShouldBe("#Pane");

			var selection = await CallAsync<LiveXamlSelection>(server, ToolNames.XamlSelection, new { sessionId }, cancellationToken);
			selection.Selected.ShouldBeTrue();
			selection.Handle.ShouldBe(selected.Handle);

			var cleared = await CallAsync<LiveXamlSelection>(server, ToolNames.XamlDeselect, new { sessionId }, cancellationToken);
			cleared.Selected.ShouldBeFalse();

			var detached = await CallAsync<LiveSessionDetached>(server, ToolNames.DebugDetach, new { sessionId }, cancellationToken);
			detached.Detached.ShouldBeTrue($"expected the detach to happen; got: {detached.Detail}");
			child.HasExited.ShouldBeFalse("a detach leaves the app running");
		}
		finally
		{
			if (!child.HasExited) child.Kill(entireProcessTree: true);
		}
	}

	/// <summary>
	/// One tool call, its structured result read as <typeparamref name="T"/>. A call the server answered as an error
	/// fails here with the server's own words.
	/// </summary>
	private static async Task<T> CallAsync<T>(RoseServerProcess server, string tool, object arguments, CancellationToken cancellationToken)
	{
		using var reply = await server.CallToolAsync(tool, JsonSerializer.Serialize(arguments), cancellationToken);
		var root = reply.RootElement;
		if (root.TryGetProperty("error", out var error)) throw new ShouldAssertException($"{tool} failed: {error}");

		var result = root.GetProperty("result");
		var isError = result.TryGetProperty("isError", out var flag) && flag.GetBoolean();
		if (isError || !result.TryGetProperty("structuredContent", out var structured))
		{
			throw new ShouldAssertException($"{tool} answered with no result: {result}");
		}

		return structured.Deserialize<T>(ContractJson.Options) ?? throw new ShouldAssertException($"{tool} answered null.");
	}
}

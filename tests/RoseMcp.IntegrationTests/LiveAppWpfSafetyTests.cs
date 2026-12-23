using System.Collections.Concurrent;
using System.Diagnostics;

using RoseMcp.Broker;
using RoseMcp.Contracts;

using static RoseMcp.IntegrationTests.ProbeTargetSession;
using static RoseMcp.IntegrationTests.TestToolchain;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// What a WPF live edit and the overlay must never do to somebody's app: write into its data, change a window the file
/// does not belong to, leave a hole where an element was, report as applied what is not, keep a dialog from the mouse,
/// or go missing once a sign-in window closes.
/// <para>
/// Each asserts what the app holds afterwards, the neighbours included, because every one of these faults comes back
/// from the tap as <c>applied</c>.
/// </para>
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfSafetyTests(WpfProbeApp wpf)
{
	/// <summary>
	/// A literal in place of a two-way binding shows on screen and never reaches the app's data, and markup changed back
	/// gets the binding back.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task An_edit_over_a_two_way_binding_does_not_write_to_the_apps_data()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken, "--edit-window");

		var bound = Markup("EditWindow");
		var literal = Replaced(bound, "IsChecked=\"{Binding Saved, Mode=TwoWay}\"", "IsChecked=\"True\"");

		(await app.ApplyAsync(bound, literal, cancellationToken)).Applied.ShouldBe(1);
		(await app.ValueAsync("#Bound", "IsChecked", cancellationToken)).ShouldBe("True");
		(await app.ValueAsync("#Writes", "Text", cancellationToken)).ShouldBe("writes: 0");

		(await app.ApplyAsync(literal, bound, cancellationToken)).Applied.ShouldBe(1);
		(await app.ValueAsync("#Bound", "IsChecked", cancellationToken)).ShouldBe("False");
		(await app.ValueAsync("#Writes", "Text", cancellationToken)).ShouldBe("writes: 0");
	}

	/// <summary>An edit to one window's file changes that window, and is refused, changing nothing, while it is not open.</summary>
	[Test]
	[WpfProbe]
	public async Task An_edit_lands_on_the_window_the_file_declares_or_nowhere()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		var was = Markup("SecondWindow");
		var now = Replaced(was, "Title=\"Rose WPF Probe, second window\"", "Title=\"edited\"");

		await using (var both = await AttachedAsync(cancellationToken, "--second-window"))
		{
			(await both.ApplyAsync(was, now, cancellationToken)).Applied.ShouldBe(1);
			(await both.TitleAsync("SecondWindow", cancellationToken)).ShouldBe("edited");
			(await both.TitleAsync("MainWindow", cancellationToken)).ShouldBe("Rose WPF Probe");
		}

		await using var mainOnly = await AttachedAsync(cancellationToken);
		var refused = await mainOnly.ApplyAsync(was, now, cancellationToken);
		refused.Applied.ShouldBe(0);
		refused.Results.ShouldHaveSingleItem().Status.ShouldContain("no Rose.ProbeApp.Wpf.SecondWindow");
		(await mainOnly.TitleAsync("MainWindow", cancellationToken)).ShouldBe("Rose WPF Probe");
	}

	/// <summary>The body of a control is what markup counts, not the header written as a property, and an unnamed element keeps its place beside one being removed.</summary>
	[Test]
	[WpfProbe]
	public async Task An_edit_lands_on_the_element_and_not_its_neighbour()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken, "--edit-window");

		var was = Markup("EditWindow");
		var now = Replaced(was, "<TextBlock Text=\"body\" />", "<TextBlock Text=\"edited\" />");
		now = Replaced(now, "<Border x:Name=\"Doomed\" Width=\"10\" Height=\"4\" />", string.Empty);
		now = Replaced(now, "<Border Width=\"20\" Height=\"4\" />", "<Border Width=\"30\" Height=\"4\" /><TextBlock>added</TextBlock>");

		var applied = await app.ApplyAsync(was, now, cancellationToken);
		applied.Applied.ShouldBe(applied.Results.Count, Describe(applied));

		var tree = await app.Session.ReadXamlTreeAsync(cancellationToken);
		var texts = await app.TextsAsync(tree, cancellationToken);
		texts.ShouldContain("header");
		texts.ShouldContain("edited");
		texts.ShouldNotContain("body");
		(await app.ValueAsync("#Siblings/Border[0]", "Width", cancellationToken)).ShouldBe("30");
		(await app.ValueAsync("#Siblings/TextBlock[0]", "Text", cancellationToken)).ShouldBe("added");
		tree.Nodes.ShouldNotContain(node => node.Name == "Doomed");
	}

	/// <summary>
	/// A container that holds one child has it swapped in one step, and keeps the one it had when the new one cannot be
	/// built; an element that cannot be built whole does not go in at all, nor write into the one built before it.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task A_child_is_replaced_whole_or_kept()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken, "--edit-window");

		var was = Markup("EditWindow");
		const string Child = "<TextBlock Text=\"original\" />";

		var broken = await app.ApplyAsync(was, Replaced(was, Child, "<Button Content=\"new\" NoSuchProperty=\"1\" />"), cancellationToken);
		broken.Applied.ShouldBe(0, Describe(broken));
		(await app.ValueAsync("#Single/TextBlock[0]", "Text", cancellationToken)).ShouldBe("original");

		var swapped = Replaced(was, Child, "<Button Content=\"new\" Style=\"{StaticResource LocalStyle}\" />");
		var applied = await app.ApplyAsync(was, swapped, cancellationToken);
		applied.Applied.ShouldBe(2, Describe(applied));
		(await app.ValueAsync("#Single/Button[0]", "Tag", cancellationToken)).ShouldBe("styled here", "a style the window declares is found before the element is in it");

		var twoAdded = Replaced(swapped, "<StackPanel x:Name=\"Siblings\">", "<StackPanel x:Name=\"Siblings\"><TextBlock Text=\"first\" /><NoSuchControl Text=\"second\" />");
		var partly = await app.ApplyAsync(swapped, twoAdded, cancellationToken);
		partly.Applied.ShouldBe(1, Describe(partly));
		(await app.ValueAsync("#Siblings/TextBlock[0]", "Text", cancellationToken)).ShouldBe("first");
	}

	/// <summary>A resource that cannot be rebuilt whole is left as it was, and a key that names nothing is refused.</summary>
	[Test]
	[WpfProbe]
	public async Task A_resource_that_cannot_be_built_is_not_replaced()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken, "--edit-window");

		var was = Markup("EditWindow");
		var restyled = Replaced(was, "Value=\"styled here\"", "Value=\"changed\"");
		(await app.ApplyAsync(was, restyled, cancellationToken)).Applied.ShouldBe(0);

		var styled = Replaced(was, "<TextBlock Text=\"original\" />", "<Button Style=\"{DynamicResource LocalStyle}\" />");
		(await app.ApplyAsync(was, styled, cancellationToken)).Applied.ShouldBe(2);
		(await app.ValueAsync("#Single/Button[0]", "Tag", cancellationToken)).ShouldBe("styled here");

		var background = Replaced(was, "<Border x:Name=\"Single\">", "<Border x:Name=\"Single\" Background=\"{DynamicResource {x:Static SystemColors.HighlightBrushKey}}\">");
		(await app.ApplyAsync(was, background, cancellationToken)).Applied.ShouldBe(1);
		(await app.ValueAsync("#Single", "Background", cancellationToken)).ShouldNotBeNullOrEmpty();

		var typo = Replaced(was, "<Border x:Name=\"Single\">", "<Border x:Name=\"Single\" Background=\"{DynamicResource NoSuchKey}\">");
		(await app.ApplyAsync(was, typo, cancellationToken)).Results.ShouldHaveSingleItem().Status.ShouldContain("no resource of that key");
	}

	/// <summary>
	/// An edit the busy UI thread never reached is reported as not applied, does not land later, and is made by applying
	/// the same file again.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task An_edit_withdrawn_from_a_busy_app_can_be_made_again()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken, "--edit-window", "--drive-toolbar");

		var file = Path.Combine(Path.GetTempPath(), $"rose-wpf-busy-{Guid.NewGuid():N}.xaml");
		try
		{
			var was = Markup("EditWindow");
			File.WriteAllText(file, was);
			(await app.Session.ApplyXamlAsync(null, null, file, cancellationToken)).Detail.ShouldBeNull();

			File.WriteAllText(file, Replaced(was, "<StackPanel x:Name=\"Siblings\">", "<StackPanel x:Name=\"Siblings\"><TextBlock Text=\"added\" />"));
			await app.SendAsync("block 14", "blocking", cancellationToken);
			var busy = await app.Session.ApplyXamlAsync(null, null, file, cancellationToken);
			busy.Applied.ShouldBe(0);
			busy.Results.ShouldHaveSingleItem().Status.ShouldNotBe("applied");

			await Task.Delay(TimeSpan.FromSeconds(6), cancellationToken);
			(await app.Session.ReadXamlTreeAsync(cancellationToken)).Nodes.ShouldNotContain(node => node.Address == "#Siblings/TextBlock[0]", "a withdrawn edit never lands");

			(await app.Session.ApplyXamlAsync(null, null, file, cancellationToken)).Applied.ShouldBe(1);
			(await app.Session.ReadXamlTreeAsync(cancellationToken)).Nodes.Count(node => node.Address?.StartsWith("#Siblings/TextBlock[", StringComparison.Ordinal) == true).ShouldBe(1);
		}
		finally
		{
			File.Delete(file);
		}
	}

	/// <summary>The toolbar moves to the main window when the sign-in window it was put up over closes, and Select arms there.</summary>
	[Test]
	[WpfProbe]
	public async Task The_overlay_follows_the_app_past_its_sign_in_window()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken, "--sign-in");
		(await TapWindows.WaitForAsync(app.ProcessId, TapWindows.WpfToolbarTitle, TimeSpan.FromSeconds(5), cancellationToken)).Count.ShouldBe(1);
		(await app.Session.ReadXamlTreeAsync(cancellationToken)).Nodes.ShouldNotContain(node => node.Name == "RootGrid", "the sign-in window has to be what is covered for this to prove anything");

		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
		while (!(await app.Session.ReadXamlTreeAsync(cancellationToken)).Nodes.Any(node => node.Name == "RootGrid"))
		{
			(DateTime.UtcNow < deadline).ShouldBeTrue("the main window never opened");
			await Task.Delay(500, cancellationToken);
		}

		await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
		TapWindows.Titled(app.ProcessId, TapWindows.WpfToolbarTitle).Count.ShouldBe(1);
		(await app.Session.EnterXamlSelectModeAsync(includeAllElements: false, justMyXaml: true, cancellationToken)).Armed.ShouldBeTrue();
	}

	/// <summary>A dialog the app opens while Rulers is armed takes the mouse: the click reaches its button.</summary>
	[Test]
	[WpfProbe]
	public async Task A_dialog_takes_the_mouse_while_a_mode_is_armed()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAsync(cancellationToken, "--drive-toolbar");
		(await app.Session.EnterXamlSelectModeAsync(false, true, arm: true, cancellationToken, mode: "rulers")).Mode.ShouldBe("rulers");

		app.BringToFront();
		await app.SendAsync("dialog open", "opening", cancellationToken);
		var at = (await app.LineAsync(line => line.StartsWith("dialog ", StringComparison.Ordinal), cancellationToken)).Split(' ');
		var (x, y) = (int.Parse(at[1]), int.Parse(at[2]));
		app.MakeClickable(x, y);
		RealPointer.MoveTo(x, y);
		await Task.Delay(200, cancellationToken);
		if (!RealPointer.Click()) MachineLimit.Reached("Windows took no input from SendInput: the desktop is locked or not interactive.");

		await app.LineAsync(line => line == "dialog clicked", cancellationToken);
		(await app.Session.ReadXamlSelectionAsync(cancellationToken)).Mode.ShouldBe("rulers", "the mode stays on for the window it covers");
	}

	private static string Markup(string window) =>
		File.ReadAllText(Path.Combine(RepositoryRoot(), "tests", "apps", "wpf", window + ".xaml"));

	private static string Replaced(string markup, string was, string now)
	{
		markup.ShouldContain(was, Case.Sensitive, $"the probe markup no longer holds {was}");
		return markup.Replace(was, now, StringComparison.Ordinal);
	}

	private static string Describe(LiveXamlApplyResult applied) =>
		string.Join(" | ", applied.Results.Select(result => $"{result.Kind} {result.Target} '{result.Property}': {result.Status}"));

	private async Task<App> AttachedAsync(CancellationToken cancellationToken, params string[] arguments)
	{
		var executable = await wpf.TakeAsync(cancellationToken);
		var child = Process.Start(new ProcessStartInfo(executable, arguments)
		{
			UseShellExecute = false,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			WorkingDirectory = Path.GetDirectoryName(executable),
		})!;
		var manager = CreateManager();
		try
		{
			await LiveAppWpfParityTests.WaitForWindowAsync(child, cancellationToken);
			var session = await manager.StartAsync(AttachTo(child.Id), cancellationToken);
			session.Describe().State.ShouldBe(LiveAppSessionState.Ready);
			return new App(child, manager, session);
		}
		catch
		{
			await manager.DisposeAsync();
			if (!child.HasExited) child.Kill(entireProcessTree: true);
			throw;
		}
	}

	/// <summary>A probe this test started, attached to and ended with it.</summary>
	private sealed class App : IAsyncDisposable
	{
		private readonly Process _child;
		private readonly LiveAppSessionManager _manager;
		private readonly ConcurrentQueue<string> _lines = new();

		public App(Process child, LiveAppSessionManager manager, LiveAppSession session)
		{
			(_child, _manager, Session) = (child, manager, session);
			child.OutputDataReceived += (_, line) =>
			{
				if (line.Data is { } data) _lines.Enqueue(data);
			};
			child.BeginOutputReadLine();
		}

		public LiveAppSession Session { get; }

		public int ProcessId => _child.Id;

		public async Task<LiveXamlApplyResult> ApplyAsync(string was, string now, CancellationToken cancellationToken)
		{
			var applied = await Session.ApplyXamlAsync(was, now, filePath: null, cancellationToken);
			applied.Detail.ShouldBeNull();
			return applied;
		}

		public async Task<string?> ValueAsync(string address, string property, CancellationToken cancellationToken)
		{
			var tree = await Session.ReadXamlTreeAsync(cancellationToken);
			var node = tree.Nodes.SingleOrDefault(candidate => candidate.Address == address)
				?? throw new ShouldAssertException($"Nothing in the tree is at {address}.");
			return await ValueAsync(node.Handle, property, cancellationToken);
		}

		public async Task<string?> TitleAsync(string window, CancellationToken cancellationToken)
		{
			var tree = await Session.ReadXamlTreeAsync(cancellationToken);
			return await ValueAsync(tree.Nodes.Single(node => node.TypeName == "Rose.ProbeApp.Wpf." + window).Handle, "Title", cancellationToken);
		}

		public async Task<List<string?>> TextsAsync(LiveXamlTree tree, CancellationToken cancellationToken)
		{
			var texts = new List<string?>();
			foreach (var node in tree.Nodes.Where(node => node.TypeName == "System.Windows.Controls.TextBlock"))
			{
				texts.Add(await ValueAsync(node.Handle, "Text", cancellationToken));
			}

			return texts;
		}

		public async Task SendAsync(string command, string answer, CancellationToken cancellationToken)
		{
			await _child.StandardInput.WriteLineAsync(command.AsMemory(), cancellationToken);
			await _child.StandardInput.FlushAsync(cancellationToken);
			await LineAsync(line => line == answer, cancellationToken);
		}

		public async Task<string> LineAsync(Func<string, bool> wanted, CancellationToken cancellationToken)
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
			while (DateTime.UtcNow < deadline)
			{
				while (_lines.TryDequeue(out var line))
				{
					if (wanted(line)) return line;
				}

				await Task.Delay(50, cancellationToken);
			}

			throw new TimeoutException("The probe never wrote the line this waits for.");
		}

		/// <summary>Brings the probe to the front. Before a dialog opens, since Windows does not raise the disabled window behind one.</summary>
		public void BringToFront()
		{
			_child.Refresh();
			RealPointer.BringToFront(_child.MainWindowHandle);
		}

		/// <summary>Checks one of the probe's own windows is under the point, so a click there lands in the probe.</summary>
		public void MakeClickable(int x, int y)
		{
			if (TapWindows.ProcessOf(RealPointer.WindowAt(x, y)) != _child.Id)
			{
				MachineLimit.Reached($"Another window covers the WPF probe at {x},{y} on this desktop, so a click there would not land in it.");
			}
		}

		public async ValueTask DisposeAsync()
		{
			try
			{
				await _manager.DisposeAsync();
			}
			finally
			{
				if (!_child.HasExited) _child.Kill(entireProcessTree: true);
				_child.Dispose();
			}
		}

		private async Task<string?> ValueAsync(ulong handle, string property, CancellationToken cancellationToken)
		{
			var read = await Session.ReadXamlPropertiesAsync(handle, includeDefaults: true, cancellationToken);
			read.Detail.ShouldBeNull();
			return read.Properties.FirstOrDefault(candidate => candidate.Name == property)?.Value;
		}
	}
}

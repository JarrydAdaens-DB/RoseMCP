using System.Diagnostics;

using RoseMcp.Broker;
using RoseMcp.Contracts;
using RoseMcp.TestSupport;

using static RoseMcp.IntegrationTests.ProbeTargetSession;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// Reading the WPF probe's live XAML through RoseMCP's WPF tap: the visual tree of every root the app has open,
/// and one element's properties with the provenance and the writability the tap reports. The WPF copies of the
/// classic UWP probe's read tests, asserting what those assert wherever WPF has the same thing to say.
/// <para>
/// Each test attaches to an app of its own, started with <c>--second-window</c> and <c>--popup</c> so every kind
/// of root is open: a WPF probe starts in about a second and needs no registration, so a fresh one costs less than
/// the care sharing would take, and a read test that owns its app cannot be disturbed by one that edits.
/// </para>
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfReadTests(WpfProbeApp wpf)
{
	private const string OverlayName = "__RoseMcpOverlay";

	/// <summary>
	/// The tree of an attached app: the probe's named elements, with the types and parents its markup gives them;
	/// the second window's and the open popup's elements as roots of their own; none of the tap's own UI; and every
	/// spelling of an element -- handle, name, <c>#name</c>, address -- reaching it, with a name nothing carries
	/// refused in the words the UWP read is refused in.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Reads_the_live_visual_tree_of_every_root_of_the_wpf_probe()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var tree = await TreeHoldingAsync(session, ["SecondCaption", "PopupCaption"], cancellationToken);

		foreach (var name in new[] { "RootGrid", "Panel", "Pane", "Counter", "Caption", "Pair", "Rows", "Attached", "Themed", "Templated" })
		{
			tree.Nodes.ShouldContain(node => node.Name == name);
		}

		var panel = tree.Nodes.Single(node => node.Name == "Panel");
		var pane = tree.Nodes.Single(node => node.Name == "Pane");
		var caption = tree.Nodes.Single(node => node.Name == "Caption");
		pane.TypeName.ShouldBe("System.Windows.Controls.Border");
		caption.TypeName.ShouldBe("System.Windows.Controls.TextBlock");
		caption.Parent.ShouldBe(pane.Handle);
		pane.Parent.ShouldBe(panel.Handle);

		// Every kind of root a WPF app has: the main window, the second window and the popup, each its own.
		var roots = tree.Nodes.Where(node => node.Parent == 0).ToArray();
		roots.Length.ShouldBeGreaterThanOrEqualTo(3, $"expected the main window, the second window and the popup as roots; got {string.Join(", ", roots.Select(root => root.TypeName))}");
		RootOf(tree, "SecondCaption").ShouldNotBe(RootOf(tree, "Caption"));
		RootOf(tree, "PopupCaption").ShouldNotBe(RootOf(tree, "Caption"));
		RootOf(tree, "PopupCaption").ShouldNotBe(RootOf(tree, "SecondCaption"));

		// The tap's own windows are RoseMCP's, not the app's, and never appear in its tree.
		tree.Nodes.ShouldNotContain(node => node.Name != null && node.Name.StartsWith(OverlayName, StringComparison.Ordinal));

		// Handles start far above the small numbers a test sends meaning "not an element".
		tree.Nodes.ShouldAllBe(node => node.Handle > uint.MaxValue);

		// The unnamed borders of Pair are told apart by position under their named anchor, as the diff counts them.
		tree.Nodes.ShouldContain(node => node.Address == "#Pair/Border[1]");

		caption.Address.ShouldBe("#Caption");
		(await session.ResolveElementAsync(caption.Handle.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken)).ShouldBe(caption.Handle);
		(await session.ResolveElementAsync("#Caption", cancellationToken)).ShouldBe(caption.Handle);
		(await session.ResolveElementAsync("Caption", cancellationToken)).ShouldBe(caption.Handle);

		var unnamed = tree.Nodes.Single(node => node.Address == "#Pair/Border[1]/TextBlock[0]");
		(await session.ResolveElementAsync(unnamed.Address!, cancellationToken)).ShouldBe(unnamed.Handle);

		var paneSubtree = await session.ReadXamlTreeAsync("Pane", offset: 0, limit: 0, cancellationToken);
		paneSubtree.Nodes.ShouldContain(node => node.Name == "Caption");
		paneSubtree.Nodes.ShouldNotContain(node => node.Name == "RootGrid");

		var missing = await Should.ThrowAsync<ArgumentException>(
			() => session.ResolveElementAsync("#NotThere", cancellationToken)).OfExactType();
		missing.Message.ShouldContain("Nothing in the live tree is called", Case.Sensitive);
	}

	/// <summary>
	/// One element's properties: what the markup set reads back <c>Local</c> with its value, a brush as its colour
	/// and a corner radius and a thickness in markup's own four-number form; nothing at the framework's default
	/// unless asked for, and more rows when it is; the theme's values as <c>DefaultStyle</c> and an inherited one as
	/// <c>Inherited</c>; an attached property by the dotted name markup sets it by; an object value by a handle that
	/// reads in turn; writability on every row, with the reason for a read-only one; no file claimed for a value
	/// the element set itself; and handle 1 refused.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Reads_the_properties_of_a_wpf_element()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(tree.Detail is null).ShouldBeTrue($"expected a tree, got detail: {tree.Detail}");
		ulong HandleOf(string name) => tree.Nodes.Single(node => node.Name == name).Handle;

		var rootGrid = await PropertiesAsync(session, HandleOf("RootGrid"), includeDefaults: false, cancellationToken);
		rootGrid.TypeName.ShouldBe("System.Windows.Controls.Grid");
		var background = Property(rootGrid, "Background");
		background.Provenance.ShouldBe("Local");
		background.Value.ShouldBe("#FF101418");
		background.ValueType.ShouldBe("System.Windows.Media.SolidColorBrush");
		rootGrid.Properties.ShouldNotContain(property => property.Provenance == "Default");

		var withDefaults = await PropertiesAsync(session, HandleOf("RootGrid"), includeDefaults: true, cancellationToken);
		withDefaults.Properties.ShouldContain(property => property.Provenance == "Default");
		withDefaults.Count.ShouldBeGreaterThan(rootGrid.Count);

		var caption = await PropertiesAsync(session, HandleOf("Caption"), includeDefaults: false, cancellationToken);
		var text = Property(caption, "Text");
		text.Value.ShouldBe("Rose WPF Probe");
		text.Provenance.ShouldBe("Local");
		text.Writable.ShouldBe(true);
		Property(caption, "FontSize").Value.ShouldBe("24");
		Property(caption, "Foreground").Value.ShouldBe("#FFE8EEF4");

		// A value the element set itself has only the element's own position, which the element row carries;
		// stamping it on every property would make a real attribution look like a made-up one.
		foreach (var property in caption.Properties.Where(property => property.Provenance == "Local"))
		{
			property.SourceFile.ShouldBeNull();
		}

		// WPF records where markup was declared only for markup loaded while its source-info switch was on, and an
		// app Rose attached to loaded its markup before Rose arrived, so the position is reported as not known.
		caption.SourceFile.ShouldBeNull();

		var pane = await PropertiesAsync(session, HandleOf("Pane"), includeDefaults: false, cancellationToken);
		Property(pane, "CornerRadius").Value.ShouldBe("8,8,8,8");
		Property(pane, "CornerRadius").ValueUnavailable.ShouldBeFalse();
		Property(pane, "Padding").Value.ShouldBe("24,24,24,24");

		// An object with no text form is its handle, and that handle reads in turn.
		var menu = Property(pane, "ContextMenu");
		ulong.TryParse(menu.Value, out var menuHandle).ShouldBeTrue($"expected the context menu as a handle, got '{menu.Value}'");
		var menuProperties = await PropertiesAsync(session, menuHandle, includeDefaults: false, cancellationToken);
		menuProperties.TypeName.ShouldBe("System.Windows.Controls.ContextMenu");

		// A resource the markup refers to dynamically is still the element's own value, and reads as the colour.
		var themed = await PropertiesAsync(session, HandleOf("Themed"), includeDefaults: false, cancellationToken);
		Property(themed, "Background").Value.ShouldBe("#FF445566");
		Property(themed, "Background").Provenance.ShouldBe("Local");

		var attached = await PropertiesAsync(session, HandleOf("Attached"), includeDefaults: true, cancellationToken);
		Property(attached, "Grid.Row").Value.ShouldBe("0");

		// The theme's style sets a button's background; the text inside its template inherits the foreground.
		var templated = await PropertiesAsync(session, HandleOf("Templated"), includeDefaults: false, cancellationToken);
		Property(templated, "Background").Provenance.ShouldBe("DefaultStyle");

		var buttonText = DescendantsOf(tree, HandleOf("Templated")).First(node => node.TypeName == "System.Windows.Controls.TextBlock");
		var inherited = await PropertiesAsync(session, buttonText.Handle, includeDefaults: false, cancellationToken);
		Property(inherited, "Foreground").Provenance.ShouldBe("Inherited");

		// Writability on every row, and a read-only property says which and why.
		var everything = await PropertiesAsync(session, HandleOf("Caption"), includeDefaults: true, cancellationToken);
		everything.Properties.ShouldAllBe(property => property.Writable != null);
		var actualWidth = Property(everything, "ActualWidth");
		actualWidth.Writable.ShouldBe(false);
		actualWidth.NotWritableReason.ShouldNotBeNull().ShouldContain("read-only");

		var refused = await session.ReadXamlPropertiesAsync(1, includeDefaults: false, cancellationToken);
		refused.Detail.ShouldNotBeNull("handle 1 is no element, and must not read as one with nothing set");
		refused.Properties.ShouldBeEmpty();
	}

	/// <summary>
	/// The inverse of the UWP quirk where reading an element's properties creates some, so a second read reports
	/// more <c>Local</c> values than the first: WPF's reads create nothing, and two reads of one element answer
	/// exactly the same rows.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task A_second_properties_read_reports_exactly_what_the_first_did()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var caption = tree.Nodes.Single(node => node.Name == "Caption");

		var first = await PropertiesAsync(session, caption.Handle, includeDefaults: false, cancellationToken);
		var second = await PropertiesAsync(session, caption.Handle, includeDefaults: false, cancellationToken);

		second.Properties.Select(Describe).ShouldBe(first.Properties.Select(Describe));
		first.Properties.Select(property => property.Name).ShouldContain("Text");
	}

	private static string Describe(LiveXamlProperty property) =>
		$"{property.Name}={property.Value} ({property.Provenance}, writable {property.Writable})";

	private static LiveXamlProperty Property(LiveXamlProperties properties, string name) =>
		properties.Properties.FirstOrDefault(property => property.Name == name)
			?? throw new ShouldAssertException($"{properties.TypeName} has no property '{name}' among: {string.Join(", ", properties.Properties.Select(property => property.Name))}");

	private static async Task<LiveXamlProperties> PropertiesAsync(LiveAppSession session, ulong handle, bool includeDefaults, CancellationToken cancellationToken)
	{
		var properties = await session.ReadXamlPropertiesAsync(handle, includeDefaults, cancellationToken);
		(properties.Detail is null).ShouldBeTrue($"expected properties of {handle}, got detail: {properties.Detail}");
		return properties;
	}

	private static ulong RootOf(LiveXamlTree tree, string name)
	{
		var byHandle = tree.Nodes.ToDictionary(node => node.Handle);
		var node = tree.Nodes.Single(candidate => candidate.Name == name);
		while (node.Parent != 0 && byHandle.TryGetValue(node.Parent, out var parent)) node = parent;

		return node.Handle;
	}

	private static IEnumerable<LiveXamlNode> DescendantsOf(LiveXamlTree tree, ulong ancestor)
	{
		var byHandle = tree.Nodes.ToDictionary(node => node.Handle);
		foreach (var node in tree.Nodes)
		{
			for (var parent = node.Parent; parent != 0 && byHandle.TryGetValue(parent, out var above); parent = above.Parent)
			{
				if (parent != ancestor) continue;

				yield return node;
				break;
			}
		}
	}

	/// <summary>
	/// The tree once every named element in <paramref name="names"/> is in it. The second window and the popup open
	/// as the main window finishes loading, which an attach can beat, so the first read may predate them.
	/// </summary>
	private static async Task<LiveXamlTree> TreeHoldingAsync(LiveAppSession session, string[] names, CancellationToken cancellationToken)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
		while (true)
		{
			var tree = await session.ReadXamlTreeAsync(cancellationToken);
			(tree.Detail is null).ShouldBeTrue($"expected a tree, got detail: {tree.Detail}");

			var missing = names.Where(name => !tree.Nodes.Any(node => node.Name == name)).ToArray();
			if (missing.Length == 0) return tree;
			if (DateTime.UtcNow > deadline) throw new ShouldAssertException($"The tree never held {string.Join(", ", missing)}.");

			await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
		}
	}

	private async Task<AttachedApp> AttachedAppAsync(CancellationToken cancellationToken)
	{
		var executable = await wpf.TakeAsync(cancellationToken);

		var start = new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(executable),
		};
		start.ArgumentList.Add("--second-window");
		start.ArgumentList.Add("--popup");
		var child = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");

		try
		{
			await WaitForWindowAsync(child, cancellationToken);
			var manager = CreateManager();
			var session = await manager.StartAsync(AttachTo(child.Id), cancellationToken);
			session.Describe().State.ShouldBe(LiveAppSessionState.Ready);
			return new AttachedApp(child, manager, session);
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
	private sealed class AttachedApp(Process child, LiveAppSessionManager manager, LiveAppSession session) : IAsyncDisposable
	{
		public LiveAppSession Session { get; } = session;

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

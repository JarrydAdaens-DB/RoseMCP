using System.Diagnostics;

using RoseMcp.Broker;
using RoseMcp.Contracts;

using static RoseMcp.IntegrationTests.ProbeTargetSession;
using static RoseMcp.IntegrationTests.TestToolchain;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// The apply path against the WPF probe, through RoseMCP's WPF tap: property edits, attached properties, clearing,
/// structural add and remove, keyed resources, refusals, the change marks' switch, and the edit-and-apply loop over a
/// file. The WPF copies of the classic UWP probe's edit tests, asserting what those assert wherever WPF has the same
/// thing to say; the rules they hold to are in <c>xaml-live-edit.md</c>.
/// <para>
/// Every edit is made the way an agent makes one: the probe's real <c>MainWindow.xaml</c> is the old markup, the same
/// text changed is the new, and what changed is read back off the running app rather than trusted from a status --
/// most of what these assert is there because a status that said <c>applied</c> was once the only evidence, and it
/// lied. Each test attaches to an app of its own, because a WPF probe starts in about a second and an edit test that
/// owns its app cannot disturb, or be disturbed by, another.
/// </para>
/// </summary>
[Category("ProbeApp")]
[ClassDataSource<WpfProbeApp>(Shared = SharedType.PerAssembly)]
public sealed class LiveAppWpfEditTests(WpfProbeApp wpf)
{
	/// <summary>
	/// A Double and a struct whose value is a single number, which fail in different ways: the diff calls
	/// <c>CornerRadius="0"</c> a CornerRadius by name, and its hint is UWP's spelling, which the tap reads as a hint
	/// and maps. Both are read back. The edit carries the value the provider read before it, lands on the handle the
	/// tree hands out, and the session records it as a window reads it.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Live_edits_a_property_on_the_wpf_probe()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, "FontSize=\"24\"", "FontSize=\"40\"");
		newXaml = Replaced(newXaml, "Padding=\"24\" CornerRadius=\"8\"", "Padding=\"24\" CornerRadius=\"0\"");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var fontSize = Result(applied, "#Caption", "FontSize");
		fontSize.Status.ShouldBe("applied");
		Result(applied, "#Pane", "CornerRadius").Status.ShouldBe("applied");
		applied.Applied.ShouldBe(2);

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var caption = tree.Nodes.Single(node => node.Name == "Caption");
		(await ValueAsync(session, tree, "#Caption", "FontSize", cancellationToken)).ShouldBe("40");
		(await ValueAsync(session, tree, "#Pane", "CornerRadius", cancellationToken)).ShouldBe("0,0,0,0");

		fontSize.Handle.ShouldBe(caption.Handle);
		fontSize.OldValue.ShouldBe("24");

		var recorded = session.XamlChanges.Snapshot().Changes.Select(kept => kept.Change).LastOrDefault(
			change => change.Handle == caption.Handle && change.Property == "FontSize");
		recorded.ShouldNotBeNull("an edit that took is recorded for the session");
		recorded!.OldValue.ShouldBe("24");
		recorded.NewValue.ShouldBe("40");
	}

	/// <summary>
	/// A value holding the characters the wire is delimited by reaches the app intact. Unescaped on the way out, a tab
	/// moves every field after it and a newline splits one command into two; a backslash is the escape character
	/// itself, the one an escape table most easily leaves out.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Applies_a_value_holding_a_tab_a_newline_and_a_backslash_and_reads_it_back_intact()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		// Character references, because an XML parser turns a literal tab or newline in an attribute into a space.
		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, "Text=\"Rose WPF Probe\"", "Text=\"one&#9;two&#10;three\\four\"");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");
		Result(applied, "#Caption", "Text").Status.ShouldBe("applied");

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(await ValueAsync(session, tree, "#Caption", "Text", cancellationToken)).ShouldBe("one\ttwo\nthree\\four");
	}

	/// <summary>
	/// An element the markup never named, told from its twin by position under a named anchor. The twin is read back
	/// too and has to be untouched, because the failure this guards put the change on a plausible neighbour and
	/// reported success either way.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Live_edits_an_unnamed_element_by_its_address()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, "<Border Background=\"#FF2A3A2A\"", "<Border Background=\"#FF00FF00\"");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");
		Result(applied, "#Pair/Border[1]", "Background").Status.ShouldBe("applied");

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(await ValueAsync(session, tree, "#Pair/Border[1]", "Background", cancellationToken)).ShouldBe("#FF00FF00");
		(await ValueAsync(session, tree, "#Pair/Border[0]", "Background", cancellationToken)).ShouldBe("#FF3A2A2A");
	}

	/// <summary>
	/// An unnamed item of a list, addressed the way its markup counts it, <c>#Items/ListBoxItem[1]</c>. In the visual
	/// tree a list box's items sit under its template's border, scroll viewer and panel, so the markup's address
	/// names nothing there; the tap walks a markup path through the logical tree, where the items are the list box's
	/// own children in markup order. The named first item is read back too and has to be untouched.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Live_edits_an_unnamed_item_by_the_address_its_markup_gives_it()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, "<ListBoxItem Content=\"second item\" />", "<ListBoxItem Content=\"second, edited\" />");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var edit = Result(applied, "#Items/ListBoxItem[1]", "Content");
		edit.Status.ShouldBe("applied", Describe(applied));
		edit.OldValue.ShouldBe("second item");

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var edited = tree.Nodes.Where(node => node.TypeName == "System.Windows.Controls.ListBoxItem").ToList();
		edited.Count.ShouldBe(3);
		var contents = new List<string?>();
		foreach (var item in edited)
		{
			var properties = await session.ReadXamlPropertiesAsync(item.Handle, includeDefaults: false, cancellationToken);
			contents.Add(properties.Properties.FirstOrDefault(property => property.Name == "Content")?.Value);
		}

		contents.ShouldBe(["first item", "second, edited", "third item"]);
		edit.Handle.ShouldBe(edited[1].Handle);
	}

	/// <summary>
	/// <c>Grid.Row</c> set and read back by the dotted name markup set it by: an attached property is declared on its
	/// owner, not on the element it is set on, so the tap finds the owner type and its <c>RowProperty</c>. The diff's
	/// hint for a bare number is a Double, which a row cannot hold, so this also proves the hint gives way to the
	/// property's own type.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Sets_an_attached_property_on_the_live_tree()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, "Grid.Row=\"0\"", "Grid.Row=\"1\"");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var edit = Result(applied, "#Attached", "Grid.Row");
		edit.Status.ShouldBe("applied");
		edit.OldValue.ShouldBe("0");

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(await ValueAsync(session, tree, "#Attached", "Grid.Row", cancellationToken)).ShouldBe("1");
	}

	/// <summary>
	/// An attribute taken out of the markup clears the property on the live element: the value it had is the old
	/// value, and afterwards the property is no longer the element's own.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Clears_a_property_on_the_live_tree()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, "Text=\"Rose WPF Probe\" Foreground=\"#FFE8EEF4\"", "Text=\"Rose WPF Probe\"");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var edit = applied.Results.Single(result => result.Kind == "ClearProperty");
		edit.Target.ShouldBe("#Caption");
		edit.Property.ShouldBe("Foreground");
		edit.Status.ShouldBe("applied");
		edit.OldValue.ShouldBe("#FFE8EEF4");

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var caption = tree.Nodes.Single(node => node.Name == "Caption");
		var properties = await session.ReadXamlPropertiesAsync(caption.Handle, includeDefaults: true, cancellationToken);
		var foreground = properties.Properties.Single(property => property.Name == "Foreground");
		foreground.Provenance.ShouldNotBe("Local");
		foreground.Value.ShouldNotBe("#FFE8EEF4");
	}

	/// <summary>
	/// Removing the second of two unnamed siblings. The two differ only in colour, so an index off by one removes the
	/// wrong one and everything else still reads as success; the survivor's colour is what tells them apart.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Removes_an_element_from_the_live_tree()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var oldXaml = ProbeMarkup();
		var newXaml = WithoutSecondPairBorder(oldXaml, replacement: string.Empty);

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var removal = applied.Results.Single(result => result.Kind == "RemoveChild");
		removal.Target.ShouldBe("#Pair/Border[1]");
		removal.Status.ShouldBe("applied");

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		tree.Nodes.Where(node => node.Address is "#Pair/Border[0]" or "#Pair/Border[1]").ShouldHaveSingleItem().Address.ShouldBe("#Pair/Border[0]");
		(await ValueAsync(session, tree, "#Pair/Border[0]", "Background", cancellationToken)).ShouldBe("#FF3A2A2A");
	}

	/// <summary>
	/// An add, a remove and a property edit in one apply. The added element arrives built rather than merely present:
	/// its own property is set and the child it was given is under it. A Grid is answered from the types the live tree
	/// already reports; a Rectangle, which the probe has none of and which lives in another namespace, can only come
	/// from the namespaces tried after. The removal resolves against the tree as the batch began, so it removes the
	/// Border it named and not the Grid the add just put in its place.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Adds_removes_and_retypes_in_one_apply()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		const string Added = "<Grid Background=\"#FF00FFFF\"><Rectangle Fill=\"#FFFF00FF\" Width=\"10\" Height=\"10\" /></Grid>";
		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(WithoutSecondPairBorder(oldXaml, Added), "Text=\"ticks: 0\"", "Text=\"ticks: 0\" Opacity=\"0.5\"");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var reported = Describe(applied);
		applied.Results.Single(result => result.Kind == "AddChild").Status.ShouldBe("applied", reported);
		applied.Results.Single(result => result.Kind == "RemoveChild").Status.ShouldBe("applied", reported);
		Result(applied, "#Counter", "Opacity").Status.ShouldBe("applied", reported);

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(await ValueAsync(session, tree, "#Pair/Grid[0]", "Background", cancellationToken)).ShouldBe("#FF00FFFF");
		var nested = tree.Nodes.SingleOrDefault(node => node.Address == "#Pair/Grid[0]/Rectangle[0]");
		nested.ShouldNotBeNull("the nested child goes in with the element it was added under");
		nested!.TypeName.ShouldBe("System.Windows.Shapes.Rectangle");
		(await ValueAsync(session, tree, "#Pair/Grid[0]/Rectangle[0]", "Fill", cancellationToken)).ShouldBe("#FFFF00FF");

		tree.Nodes.Where(node => node.Address is "#Pair/Border[0]" or "#Pair/Border[1]").ShouldHaveSingleItem();
		(await ValueAsync(session, tree, "#Counter", "Opacity", cancellationToken)).ShouldBe("0.5");
	}

	/// <summary>
	/// A keyed brush replaced, and the element using it through <c>DynamicResource</c> follows. That form is WPF's
	/// counterpart of UWP's <c>ThemeResource</c>: a <c>StaticResource</c> took the value once, when it was built, and
	/// replacing what the key means moves nothing on screen.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Replaces_a_keyed_resource_on_the_live_tree()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		const string Was = "#FF445566";
		const string Now = "#FFAA3300";
		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, $"x:Key=\"ProbeAccent\" Color=\"{Was}\"", $"x:Key=\"ProbeAccent\" Color=\"{Now}\"");

		var before = await session.ReadXamlTreeAsync(cancellationToken);
		(await ValueAsync(session, before, "#Themed", "Background", cancellationToken)).ShouldBe(Was);

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var edit = applied.Results.Single(result => result.Kind == "SetResource");
		edit.Target.ShouldBe("#RootGrid");
		edit.Property.ShouldBe("ProbeAccent");
		edit.Status.ShouldBe("applied", Describe(applied));

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(await ValueAsync(session, tree, "#Themed", "Background", cancellationToken)).ShouldBe(Now);
	}

	/// <summary>
	/// The root element of the markup is <c>&lt;Window x:Class=...&gt;</c> while the live root is the app's own
	/// <c>MainWindow</c>, so the diff's address for it, <c>Window[0]</c>, names no root by its local type. The WPF tap
	/// finds the root by the type it derives from, so a change to the window's own attributes lands on the window.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Live_edits_the_root_window_by_the_type_markup_names_it_by()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, "Title=\"Rose WPF Probe\"", "Title=\"Rose WPF Probe, edited\"");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var edit = applied.Results.Single(result => result.Property == "Title");
		edit.Target.ShouldBe("Window[0]");
		edit.Status.ShouldBe("applied");
		edit.OldValue.ShouldBe("Rose WPF Probe");

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		var window = tree.Nodes.First(node => node.Parent == 0 && node.TypeName.EndsWith(".MainWindow", StringComparison.Ordinal));
		var properties = await session.ReadXamlPropertiesAsync(window.Handle, includeDefaults: false, cancellationToken);
		properties.Properties.Single(property => property.Name == "Title").Value.ShouldBe("Rose WPF Probe, edited");
	}

	/// <summary>
	/// What the tap cannot do is said, per edit, in words that name the reason, and the batch goes on past it: an
	/// attribute that names no property, a read-only property, and a child added under an element with nowhere to put
	/// one, in the same apply as an edit that takes.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Refuses_the_edits_it_cannot_make_and_applies_the_rest()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var oldXaml = ProbeMarkup();
		var newXaml = Replaced(oldXaml, "Text=\"ticks: 0\"", "Text=\"ticks: 0\" NoSuchProperty=\"1\" ActualWidth=\"10\"");
		newXaml = Replaced(newXaml, "FontSize=\"24\" />", "FontSize=\"40\"><Border /></TextBlock>");

		var applied = await session.ApplyXamlAsync(oldXaml, newXaml, filePath: null, cancellationToken);
		(applied.Detail is null).ShouldBeTrue($"expected an apply, got detail: {applied.Detail}");

		var reported = Describe(applied);
		Result(applied, "#Counter", "NoSuchProperty").Status.ShouldBe("property not found", reported);
		Result(applied, "#Counter", "ActualWidth").Status.ShouldStartWith("read-only: FrameworkElement.ActualWidth", customMessage: reported);
		applied.Results.Single(result => result.Kind == "AddChild").Status.ShouldStartWith("cannot add: its parent exposes no children collection", customMessage: reported);
		Result(applied, "#Caption", "FontSize").Status.ShouldBe("applied", reported);

		var tree = await session.ReadXamlTreeAsync(cancellationToken);
		(await ValueAsync(session, tree, "#Caption", "FontSize", cancellationToken)).ShouldBe("40");
		applied.Notes.ShouldContain(note => note.Contains("NoSuchProperty", StringComparison.Ordinal));
	}

	/// <summary>
	/// The app's change marks are switched from the host the way the toolbar's Changes chip switches them, and the
	/// answer is where the tap says the switch is afterwards. On is where it starts and where it is left.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Switches_the_apps_change_marks_off_and_on()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var off = await session.SetXamlChangeMarksAsync(shown: false, cancellationToken);
		off.ChangeMarks.ShouldBe(false, $"expected the marks off; got detail: {off.Detail}");

		var on = await session.SetXamlChangeMarksAsync(shown: true, cancellationToken);
		on.ChangeMarks.ShouldBe(true, $"expected the marks back on; got detail: {on.Detail}");
	}

	/// <summary>
	/// The edit-to-live loop, as an agent drives it: the first apply for a file records a baseline and sends nothing;
	/// the file is edited and applied with nothing but its path; edited again and applied again; and the running app
	/// follows each time. The second edit changes a different property, so a baseline still sitting on the original
	/// would come back with two edits rather than one. A copy of the probe's markup is edited, so a failure part way
	/// through leaves no tracked file modified.
	/// </summary>
	[Test]
	[WpfProbe]
	public async Task Applies_successive_file_edits_to_the_running_app()
	{
		var cancellationToken = TestContext.Current!.Execution.CancellationToken;
		await using var app = await AttachedAppAsync(cancellationToken);
		var session = app.Session;

		var original = ProbeMarkup();
		var editable = Path.Combine(Path.GetTempPath(), $"rose-wpf-apply-{Guid.NewGuid():N}.xaml");
		try
		{
			File.WriteAllText(editable, original);
			var baseline = await session.ApplyXamlAsync(null, null, editable, cancellationToken);
			(baseline.Detail is null).ShouldBeTrue($"expected a baseline, got detail: {baseline.Detail}");
			baseline.Results.ShouldBeEmpty();
			baseline.Notes.ShouldNotBeEmpty("a first apply says why it sent nothing");

			File.WriteAllText(editable, Replaced(original, "FontSize=\"24\"", "FontSize=\"40\""));
			var fontSize = await session.ApplyXamlAsync(null, null, editable, cancellationToken);
			(fontSize.Detail is null).ShouldBeTrue($"expected an apply, got detail: {fontSize.Detail}");
			var sizeEdit = fontSize.Results.ShouldHaveSingleItem();
			sizeEdit.Target.ShouldBe("#Caption");
			sizeEdit.Property.ShouldBe("FontSize");
			sizeEdit.Status.ShouldBe("applied");

			var afterFirst = await session.ReadXamlTreeAsync(cancellationToken);
			(await ValueAsync(session, afterFirst, "#Caption", "FontSize", cancellationToken)).ShouldBe("40");

			File.WriteAllText(editable, Replaced(Replaced(original, "FontSize=\"24\"", "FontSize=\"40\""), "Text=\"Rose WPF Probe\"", "Text=\"Edited twice\""));
			var text = await session.ApplyXamlAsync(null, null, editable, cancellationToken);
			(text.Detail is null).ShouldBeTrue($"expected an apply, got detail: {text.Detail}");
			var textEdit = text.Results.ShouldHaveSingleItem();
			textEdit.Property.ShouldBe("Text");
			textEdit.Status.ShouldBe("applied");

			var afterSecond = await session.ReadXamlTreeAsync(cancellationToken);
			(await ValueAsync(session, afterSecond, "#Caption", "Text", cancellationToken)).ShouldBe("Edited twice");
			(await ValueAsync(session, afterSecond, "#Caption", "FontSize", cancellationToken)).ShouldBe("40");

			var unchanged = await session.ApplyXamlAsync(null, null, editable, cancellationToken);
			unchanged.Results.ShouldBeEmpty();
			unchanged.Notes.ShouldContain(note => note.Contains("unchanged since the last apply", StringComparison.Ordinal));
		}
		finally
		{
			if (File.Exists(editable)) File.Delete(editable);
		}
	}

	private static string ProbeMarkup() =>
		File.ReadAllText(Path.Combine(RepositoryRoot(), "tests", "apps", "wpf", "MainWindow.xaml"));

	private static string Replaced(string markup, string was, string now)
	{
		markup.ShouldContain(was, Case.Sensitive, $"the probe markup no longer holds {was}");
		return markup.Replace(was, now, StringComparison.Ordinal);
	}

	// The second unnamed Border under Pair, taken out and replaced with whatever is given.
	private static string WithoutSecondPairBorder(string markup, string replacement)
	{
		const string SecondBorder = "<Border Background=\"#FF2A3A2A\"";
		var start = markup.IndexOf(SecondBorder, StringComparison.Ordinal);
		start.ShouldBeGreaterThanOrEqualTo(0, "the probe markup no longer holds the second unnamed Border");
		var close = markup.IndexOf("</Border>", start, StringComparison.Ordinal) + "</Border>".Length;

		return markup.Remove(start, close - start).Insert(start, replacement);
	}

	private static LiveXamlEditResult Result(LiveXamlApplyResult applied, string target, string property) =>
		applied.Results.FirstOrDefault(result => result.Target == target && result.Property == property)
			?? throw new ShouldAssertException($"No {property} edit on {target}; the apply reported: {Describe(applied)}");

	private static string Describe(LiveXamlApplyResult applied) =>
		string.Join(" | ", applied.Results.Select(result => $"{result.Kind} {result.Target} '{result.Property}': {result.Status}"));

	private static async Task<string?> ValueAsync(LiveAppSession session, LiveXamlTree tree, string address, string property, CancellationToken cancellationToken)
	{
		var node = tree.Nodes.SingleOrDefault(candidate => candidate.Address == address)
			?? throw new ShouldAssertException($"Nothing in the tree is at {address}.");
		var properties = await session.ReadXamlPropertiesAsync(node.Handle, includeDefaults: true, cancellationToken);
		(properties.Detail is null).ShouldBeTrue($"expected properties of {address}, got detail: {properties.Detail}");

		return properties.Properties.FirstOrDefault(candidate => candidate.Name == property)?.Value;
	}

	private async Task<AttachedApp> AttachedAppAsync(CancellationToken cancellationToken)
	{
		var executable = await wpf.TakeAsync(cancellationToken);
		var child = Process.Start(new ProcessStartInfo(executable)
		{
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(executable),
		}) ?? throw new InvalidOperationException($"Could not start {executable}.");

		try
		{
			var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
			while (true)
			{
				if (child.HasExited) throw new InvalidOperationException($"The WPF probe exited with code {child.ExitCode} before it opened a window.");

				child.Refresh();
				if (child.MainWindowHandle != nint.Zero) break;
				if (DateTime.UtcNow > deadline) throw new TimeoutException("The WPF probe did not open a window within 30 seconds.");

				await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
			}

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

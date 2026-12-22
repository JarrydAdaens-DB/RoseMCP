using RoseMcp.Tap.Protocol;
using RoseMcp.Xaml.Wpf.Tap;

namespace RoseMcp.UnitTests;

/// <summary>
/// The WPF tap's port of the native taps' addressing, compiled in from the tap's own source. An address is a
/// position among siblings, and the only thing that makes one land on the element it names is that the tap
/// counts exactly as the markup diff counts, so these hold the port to the diff and to the native sentences.
/// </summary>
public sealed class WpfTapTreeTests
{
	private const ulong Window = 0x1_0000_0001;
	private const ulong Root = 0x1_0000_0002;
	private const ulong Pair = 0x1_0000_0003;
	private const ulong FirstBorder = 0x1_0000_0004;
	private const ulong FirstText = 0x1_0000_0005;
	private const ulong SecondBorder = 0x1_0000_0006;
	private const ulong SecondText = 0x1_0000_0007;
	private const ulong Toolbar = 0x1_0000_0010;
	private const ulong ToolbarButton = 0x1_0000_0011;

	/// <summary>
	/// A named element is <c>#name</c>, and an unnamed one counts earlier siblings of the same local type name
	/// under its nearest named ancestor -- the two unnamed borders of the probe's Pair are told apart.
	/// </summary>
	[Test]
	public async Task Addresses_an_unnamed_element_from_its_nearest_named_ancestor()
	{
		await Task.CompletedTask;
		var tree = ProbeTree();

		var rows = Rows(tree);

		rows[Root].ShouldBe("#RootGrid");
		rows[Pair].ShouldBe("#Pair");
		rows[FirstBorder].ShouldBe("#Pair/Border[0]");
		rows[SecondBorder].ShouldBe("#Pair/Border[1]");
		rows[SecondText].ShouldBe("#Pair/Border[1]/TextBlock[0]");
		rows[Window].ShouldBe("MainWindow[0]");
	}

	/// <summary>
	/// The diff names the second unnamed border by the same address the tree hands out, so an edit the diff
	/// computes from markup resolves to the element the markup meant.
	/// </summary>
	[Test]
	public async Task Counts_an_unnamed_element_as_the_markup_diff_counts_it()
	{
		await Task.CompletedTask;
		const string Before = """
			<Grid x:Name="RootGrid" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
			  <StackPanel x:Name="Pair">
			    <Border Padding="6"><TextBlock Text="first" /></Border>
			    <Border Padding="6"><TextBlock Text="second" /></Border>
			  </StackPanel>
			</Grid>
			""";
		var after = Before.Replace("<Border Padding=\"6\"><TextBlock Text=\"second\" />", "<Border Padding=\"9\"><TextBlock Text=\"second\" />", StringComparison.Ordinal);

		var edit = RoseMcp.XamlDiff.XamlDiff.Compute(Before, after).Edits.ShouldHaveSingleItem();
		var tree = ProbeTree();

		tree.Resolve(edit.Target, out var handle).ShouldBeEmpty();
		handle.ShouldBe(SecondBorder);
	}

	/// <summary>A bare name, a <c>#name</c> and an address all reach the same element.</summary>
	[Test]
	public async Task Resolves_a_name_a_hash_name_and_an_address_to_one_element()
	{
		await Task.CompletedTask;
		var tree = ProbeTree();

		tree.Resolve("Pair", out var byName).ShouldBeEmpty();
		tree.Resolve("#Pair", out var byHash).ShouldBeEmpty();
		tree.Resolve("#RootGrid/StackPanel[0]", out var byPath).ShouldBeEmpty();

		byName.ShouldBe(Pair);
		byHash.ShouldBe(Pair);
		byPath.ShouldBe(Pair);
	}

	/// <summary>The miss and ambiguity sentences are the native taps' word for word, because the host and the agent read them.</summary>
	[Test]
	public async Task Says_why_a_target_does_not_resolve_in_the_native_words()
	{
		await Task.CompletedTask;
		var tree = ProbeTree();
		tree.Add(new TreeNode(0x1_0000_0020, SecondBorder, 1, "System.Windows.Controls.TextBlock", "Twin", "", 0, 0));
		tree.Add(new TreeNode(0x1_0000_0021, FirstBorder, 1, "System.Windows.Controls.TextBlock", "Twin", "", 0, 0));

		tree.Resolve("#Nowhere", out _).ShouldBe("target not found: no element is named 'Nowhere'");
		tree.Resolve("Twin", out _).ShouldBe("target ambiguous: 2 elements are named 'Twin'; address one of them by its path instead");
		tree.Resolve("#Pair/Border[2]", out _).ShouldBe("target not found: no Border[2] here, among 2 element(s) of type Border");
		tree.Resolve("#Pair/Border", out _).ShouldBe("target not found: 'Border' is neither Type[index] nor #name");
		tree.Resolve("$slot", out _).ShouldBe("target not found: nothing has been built into $slot");
		tree.Resolve(string.Empty, out _).ShouldBe("target not found: no target was given");
	}

	/// <summary>
	/// Anything under the overlay's root is left out of the rows and out of the counting, so the tap's own
	/// window never shifts an address in the app.
	/// </summary>
	[Test]
	public async Task Leaves_the_taps_own_window_out_of_the_rows_and_the_counting()
	{
		await Task.CompletedTask;
		var tree = new TapTree();
		tree.Add(new TreeNode(Toolbar, 0, 0, "System.Windows.Controls.Border", TapTree.OverlayRootName, "", 0, 0));
		tree.Add(new TreeNode(ToolbarButton, Toolbar, 0, "System.Windows.Controls.Button", "", "", 0, 0));
		tree.Add(new TreeNode(Window, 0, 1, "Rose.ProbeApp.Wpf.MainWindow", "", "", 0, 0));
		tree.Add(new TreeNode(Root, Window, 0, "System.Windows.Controls.Border", "", "", 0, 0));

		var rows = Rows(tree);

		rows.Keys.ShouldBe([Window, Root], ignoreOrder: true);
		rows[Root].ShouldBe("MainWindow[0]/Border[0]");
		tree.ParentOf(ToolbarButton, out _).ShouldBeFalse();
	}

	/// <summary>Forgetting a subtree drops its descendants from the rows and from the name index.</summary>
	[Test]
	public async Task Forgets_a_subtree_and_every_name_beneath_it()
	{
		await Task.CompletedTask;
		var tree = ProbeTree();

		tree.ForgetSubtree(Pair);

		Rows(tree).Keys.ShouldBe([Window, Root], ignoreOrder: true);
		tree.Resolve("Pair", out _).ShouldBe("target not found: no element is named 'Pair'");
	}

	/// <summary>Every row carries the nine fields the host's parser reads, and each is followed by a newline.</summary>
	[Test]
	public async Task Writes_one_nine_field_row_per_element()
	{
		await Task.CompletedTask;
		var tree = ProbeTree();

		var text = tree.SnapshotRows(out var written);

		written.ShouldBe(tree.Count);
		text.ShouldEndWith("\n");
		foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
		{
			TapWire.Fields(line).Length.ShouldBe(9);
		}
	}

	private static TapTree ProbeTree()
	{
		var tree = new TapTree();
		tree.Add(new TreeNode(Window, 0, 0, "Rose.ProbeApp.Wpf.MainWindow", "", "", 0, 0));
		tree.Add(new TreeNode(Root, Window, 0, "System.Windows.Controls.Grid", "RootGrid", "", 0, 0));
		tree.Add(new TreeNode(Pair, Root, 0, "System.Windows.Controls.StackPanel", "Pair", "", 0, 0));

		// Added out of sibling order, because the walk is not what decides an index: the child index is.
		tree.Add(new TreeNode(SecondBorder, Pair, 1, "System.Windows.Controls.Border", "", "", 0, 0));
		tree.Add(new TreeNode(SecondText, SecondBorder, 0, "System.Windows.Controls.TextBlock", "", "", 0, 0));
		tree.Add(new TreeNode(FirstBorder, Pair, 0, "System.Windows.Controls.Border", "", "", 0, 0));
		tree.Add(new TreeNode(FirstText, FirstBorder, 0, "System.Windows.Controls.TextBlock", "", "", 0, 0));
		return tree;
	}

	private static Dictionary<ulong, string> Rows(TapTree tree) =>
		tree.SnapshotRows(out _)
			.Split('\n', StringSplitOptions.RemoveEmptyEntries)
			.Select(TapWire.Fields)
			.ToDictionary(fields => ulong.Parse(fields[0], System.Globalization.CultureInfo.InvariantCulture), fields => fields[8]);
}

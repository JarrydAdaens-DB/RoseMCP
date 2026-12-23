using System.Text;

using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// One element as a tree snapshot holds it: the fields of a tree row, before its address is computed.
/// </summary>
/// <param name="Handle">The handle the tap issued for the element.</param>
/// <param name="Parent">The parent's handle, or zero at a root.</param>
/// <param name="ChildIndex">The element's index among its parent's children, or among the roots.</param>
/// <param name="Type">The full type name, as the framework spells it.</param>
/// <param name="Name">The element's name, or empty.</param>
/// <param name="File">Where the element was declared, or empty where that is not known.</param>
/// <param name="Line">The declaring line, or zero.</param>
/// <param name="Column">The declaring column, or zero.</param>
internal sealed record TreeNode(ulong Handle, ulong Parent, int ChildIndex, string Type, string Name, string File, int Line, int Column);

/// <summary>
/// The tree as the tap knows it, and how to address into it: the node list, an index from name to handle,
/// and the slots an apply batch builds into.
/// <para>
/// A line-for-line port of the native taps' <c>tap_tree.h</c>, and it has to stay one. An address is a
/// position among siblings, counted the way RoseMCP's markup diff counts, so a port that counts differently
/// hands out addresses that resolve to the element next door and reports success. The miss and ambiguity
/// sentences are the native ones word for word, because the host and the agent read them.
/// </para>
/// <para>
/// Names no framework, so a unit test can compile it in and check the arithmetic without an app running. The
/// WPF tap reads the tree on demand rather than keeping it from a stream of changes, so one of these is built
/// for each question and thrown away after it.
/// </para>
/// </summary>
internal sealed class TapTree
{
	/// <summary>The name the root of every tap window carries; its subtree is never reported.</summary>
	public const string OverlayRootName = "__RoseMcpOverlay";

	private readonly List<TreeNode> _nodes = [];

	// Every element a name belongs to, rather than whichever was met last under it. A duplicated name is
	// ordinary -- a control template instantiated three times gives three PART_ContentHosts -- and a
	// single-valued map would answer such a name with an arbitrary one of them, so an edit lands on an
	// arbitrary element and reports success either way. A list is what lets the ambiguity be refused.
	private readonly Dictionary<string, List<ulong>> _byName = new(StringComparer.Ordinal);

	// Instances built during the current apply and not yet attached, by the slot name the host gave them.
	private readonly Dictionary<string, ulong> _slots = new(StringComparer.Ordinal);

	/// <summary>
	/// Whether the tap's own windows are reported. Off, so the tree is the app's UI and not RoseMCP's; turned
	/// on only to point the tree and property tools at the tap itself while working on it.
	/// </summary>
	public static bool ShowOverlayInTree { get; set; }

	/// <summary>How many elements the snapshot holds, the tap's own included.</summary>
	public int Count => _nodes.Count;

	/// <summary>The elements as they were added.</summary>
	public IReadOnlyList<TreeNode> Nodes => _nodes;

	/// <summary>Whether a target names a slot rather than something in the tree, spelled as <see cref="Resolve"/> tells them apart.</summary>
	public static bool IsSlot(string target) => target.Length > 0 && target[0] == '$';

	/// <summary>Appends an element and indexes it by name.</summary>
	public void Add(TreeNode node)
	{
		if (node.Name.Length > 0)
		{
			if (!_byName.TryGetValue(node.Name, out var handles)) _byName[node.Name] = handles = [];

			handles.Add(node.Handle);
		}

		_nodes.Add(node);
	}

	/// <summary>
	/// Drops an element and everything beneath it from the node list and the name index. Removing a border
	/// removes the text inside it too, and leaving those descendants behind would leave addresses resolving to
	/// elements the app has let go. Dropping a subtree that is already gone does nothing.
	/// </summary>
	public void ForgetSubtree(ulong root)
	{
		var children = new Dictionary<ulong, List<ulong>>();
		foreach (var node in _nodes)
		{
			if (!children.TryGetValue(node.Parent, out var list)) children[node.Parent] = list = [];

			list.Add(node.Handle);
		}

		var doomed = new HashSet<ulong> { root };
		var pending = new Stack<ulong>();
		pending.Push(root);
		while (pending.Count > 0)
		{
			if (!children.TryGetValue(pending.Pop(), out var found)) continue;

			foreach (var child in found)
			{
				if (doomed.Add(child)) pending.Push(child);
			}
		}

		_nodes.RemoveAll(node => doomed.Contains(node.Handle));

		foreach (var name in _byName.Keys.ToArray())
		{
			var handles = _byName[name];
			handles.RemoveAll(doomed.Contains);
			if (handles.Count == 0) _byName.Remove(name);
		}
	}

	/// <summary>
	/// The snapshot's rows, one <see cref="TapRows.Tree"/> row per element, each followed by a newline, the
	/// tap's own windows left out. <paramref name="written"/> is how many rows there are.
	/// </summary>
	public string SnapshotRows(out int written)
	{
		var excluded = OverlaySubtree();

		// Each element's address, computed once for the whole snapshot rather than per row. It is reported
		// because it is the only way to address an element the markup never named, and an unnamed element is
		// the ordinary case for anything inside a template.
		var paths = ComputePaths();

		var rows = new StringBuilder();
		written = 0;

		foreach (var node in _nodes)
		{
			if (excluded.Contains(node.Handle)) continue;

			var address = paths.TryGetValue(node.Handle, out var path) ? path : string.Empty;
			rows.Append(TapRows.Tree(node.Handle, node.Parent, node.ChildIndex, node.Type, node.Name, node.File, node.Line, node.Column, address));
			rows.Append('\n');
			written++;
		}

		return rows.ToString();
	}

	/// <summary>
	/// Resolves a target to exactly one element, or says why it could not: the empty string and the handle, or
	/// the reason. A bare name and a path are both accepted. Anything with no brackets and no slash is a name,
	/// including the <c>#name</c> an address is written with, so one string works whether it came from a diff,
	/// from the tree, or from somebody typing it.
	/// </summary>
	public string Resolve(string target, out ulong handle)
	{
		handle = 0;
		if (target.Length == 0) return "target not found: no target was given";

		// A slot names something built earlier in this same batch and not yet attached to anything. It is
		// checked before the tree, because it is not in the tree -- that is the whole point of it.
		if (target[0] == '$')
		{
			if (!_slots.TryGetValue(target, out var slot)) return "target not found: nothing has been built into " + target;

			handle = slot;
			return string.Empty;
		}

		var looksLikePath = target.Contains('/') || target.Contains('[');
		if (!looksLikePath) return ResolveName(target[0] == '#' ? target[1..] : target, out handle);

		return ResolvePath(target, out handle);
	}

	/// <summary>
	/// The parent of an element as the snapshot has it, false when the element is not in the snapshot at all.
	/// Asked of the same exclusion the addresses are computed against, so a caller cannot read a different tree.
	/// </summary>
	public bool ParentOf(ulong child, out ulong parent)
	{
		parent = 0;
		var index = BuildIndex();
		if (!index.ByHandle.TryGetValue(child, out var position)) return false;

		parent = _nodes[position].Parent;
		return true;
	}

	/// <summary>
	/// Every full type name in the tree whose local name matches, in the order met. The tree is the evidence
	/// for what a namespace-less type name means: an app using a Border has one in it, spelled the way this
	/// framework spells it.
	/// </summary>
	public IReadOnlyList<string> QualifiedTypesNamed(string localType)
	{
		var qualified = new List<string>();
		foreach (var node in _nodes)
		{
			if (LocalType(node.Type) != localType) continue;
			if (qualified.Contains(node.Type)) continue;

			qualified.Add(node.Type);
		}

		return qualified;
	}

	/// <summary>Names something a batch has built and not yet attached. Slots live for one batch.</summary>
	public void Bind(string slot, ulong handle) => _slots[slot] = handle;

	/// <summary>Forgets every slot, as each apply batch starts.</summary>
	public void ClearSlots() => _slots.Clear();

	/// <summary>
	/// The local half of a type name. The live tree carries <c>System.Windows.Controls.Border</c> while a path
	/// segment carries <c>Border</c>, because markup names a type by a local name and an XML prefix whose
	/// namespace nothing on this side can see. Counting and matching both happen on the local name.
	/// </summary>
	public static string LocalType(string type)
	{
		var dot = type.LastIndexOf('.');
		return dot < 0 ? type : type[(dot + 1)..];
	}

	// The handles of the tap's own windows' elements, closed over the subtree rather than assuming the
	// parent is met before the child, since one missed pass would leak the tap's UI into the answer. The
	// walk skips the tap's windows already; this is the second guard, by name, as the native taps keep it.
	private HashSet<ulong> OverlaySubtree()
	{
		var excluded = new HashSet<ulong>();
		if (ShowOverlayInTree) return excluded;

		foreach (var node in _nodes)
		{
			if (node.Name == OverlayRootName) excluded.Add(node.Handle);
		}

		if (excluded.Count == 0) return excluded;

		for (var grew = true; grew;)
		{
			grew = false;
			foreach (var node in _nodes)
			{
				if (excluded.Contains(node.Handle)) continue;
				if (!excluded.Contains(node.Parent)) continue;

				excluded.Add(node.Handle);
				grew = true;
			}
		}

		return excluded;
	}

	// Handle to position in the node list, and parent to its children in sibling order. Built once per
	// question, because a path answer that scanned the whole list per node is quadratic. The tap's own
	// windows are left out exactly as the reported snapshot leaves them out: counting an element nobody can
	// see shifts every address after it.
	private TreeIndex BuildIndex()
	{
		var excluded = OverlaySubtree();
		var index = new TreeIndex();

		for (var i = 0; i < _nodes.Count; i++)
		{
			if (excluded.Contains(_nodes[i].Handle)) continue;

			index.ByHandle[_nodes[i].Handle] = i;
		}

		for (var i = 0; i < _nodes.Count; i++)
		{
			if (excluded.Contains(_nodes[i].Handle)) continue;

			// A parent that is not itself in the snapshot makes this node a root, whether it reported zero or
			// a parent the snapshot never reached.
			var isRoot = !index.ByHandle.ContainsKey(_nodes[i].Parent);
			if (isRoot)
			{
				index.Roots.Add(i);
				continue;
			}

			if (!index.ByParent.TryGetValue(_nodes[i].Parent, out var siblings)) index.ByParent[_nodes[i].Parent] = siblings = [];

			siblings.Add(i);
		}

		// Stable sorts by child index, as the native index uses: List.Sort is not stable, OrderBy is.
		foreach (var parent in index.ByParent.Keys.ToArray())
		{
			index.ByParent[parent] = [.. index.ByParent[parent].OrderBy(i => _nodes[i].ChildIndex)];
		}

		var roots = index.Roots.OrderBy(i => _nodes[i].ChildIndex).ToList();
		index.Roots.Clear();
		index.Roots.AddRange(roots);

		return index;
	}

	// A Type[index] segment for each of one set of siblings: the local type name, and the position among those sharing
	// it. Counted for the whole set at once, because counting back from each sibling is quadratic in a wide panel.
	private string[] SegmentsOf(List<int> siblings)
	{
		var counts = new Dictionary<string, int>(StringComparer.Ordinal);
		var segments = new string[siblings.Count];
		for (var i = 0; i < siblings.Count; i++)
		{
			var local = LocalType(_nodes[siblings[i]].Type);
			var position = counts.GetValueOrDefault(local);
			counts[local] = position + 1;
			segments[i] = $"{local}[{position}]";
		}

		return segments;
	}

	// Every element's address, in one pass down from the roots. A named element is #name and anchors
	// everything beneath it, unless another element has the name too, as every instance of a template's parts does:
	// that address would be refused as ambiguous, so it is given by its place instead. An unnamed one is its parent's address plus its own segment. This is the grammar
	// RoseMcp.XamlDiff emits, so a path from a diff and a path from the tree mean the same thing. A path
	// computed here is exact, because it resolves against the tree it was computed from; a diff's is a best
	// effort, because markup's element order is not always the visual tree's.
	private Dictionary<ulong, string> ComputePaths()
	{
		var index = BuildIndex();
		var paths = new Dictionary<ulong, string>();

		var pending = new Stack<(int Node, string Segment, string ParentPath)>();
		Push(index.Roots, string.Empty);

		while (pending.Count > 0)
		{
			var (position, segment, parentPath) = pending.Pop();
			var node = _nodes[position];

			string path;
			if (node.Name.Length > 0 && _byName[node.Name].Count == 1)
			{
				path = "#" + node.Name;
			}
			else
			{
				path = parentPath.Length == 0 ? segment : parentPath + "/" + segment;
			}

			paths[node.Handle] = path;

			if (!index.ByParent.TryGetValue(node.Handle, out var children)) continue;

			Push(children, path);
		}

		return paths;

		void Push(List<int> siblings, string under)
		{
			var segments = SegmentsOf(siblings);
			for (var i = siblings.Count - 1; i >= 0; i--) pending.Push((siblings[i], segments[i], under));
		}
	}

	private static bool ParseSegment(string segment, out string type, out int index)
	{
		type = string.Empty;
		index = 0;
		if (segment.Length == 0 || segment[^1] != ']') return false;

		var open = segment.IndexOf('[');
		if (open < 0) return false;

		type = segment[..open];
		if (type.Length == 0) return false;

		var number = segment[(open + 1)..^1];
		if (number.Length == 0 || number.Any(c => c is < '0' or > '9')) return false;

		index = int.TryParse(number, out var parsed) ? parsed : int.MaxValue;
		return true;
	}

	// A name belonging to more than one element is refused rather than answered with one of them. The path
	// form is how a caller says which, so the refusal names the count and leaves a route.
	private string ResolveName(string name, out ulong handle)
	{
		handle = 0;
		if (!_byName.TryGetValue(name, out var handles) || handles.Count == 0)
		{
			return $"target not found: no element is named '{name}'";
		}

		if (handles.Count > 1)
		{
			return $"target ambiguous: {handles.Count} elements are named '{name}'; address one of them by its path instead";
		}

		handle = handles[0];
		return string.Empty;
	}

	private string ResolvePath(string path, out ulong handle)
	{
		handle = 0;
		var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
		if (segments.Length == 0) return $"target not found: '{path}' has no path segments";

		var index = BuildIndex();
		var current = 0;

		for (var s = 0; s < segments.Length; s++)
		{
			// A name identifies an element outright wherever it appears, so it is looked up rather than walked
			// to. An emitted address only carries one first; a later one comes from a caller who composed the
			// path, and honouring it costs nothing.
			if (segments[s][0] == '#')
			{
				var unresolved = ResolveName(segments[s][1..], out var named);
				if (unresolved.Length > 0) return unresolved;

				if (!index.ByHandle.TryGetValue(named, out current))
				{
					return $"target not found: '{segments[s]}' is not in the tree snapshot";
				}

				continue;
			}

			// The first segment is matched against the roots, and every later one against the children of
			// wherever the walk has reached.
			var candidates = s == 0
				? index.Roots
				: index.ByParent.TryGetValue(_nodes[current].Handle, out var children) ? children : [];

			var unstepped = Step(candidates, segments[s], ref current);
			if (unstepped.Length > 0) return unstepped;
		}

		handle = _nodes[current].Handle;
		return string.Empty;
	}

	// Matches one segment among a set of siblings, counting the way the address was written.
	private string Step(List<int> siblings, string segment, ref int current)
	{
		if (!ParseSegment(segment, out var type, out var wanted))
		{
			return $"target not found: '{segment}' is neither Type[index] nor #name";
		}

		var position = 0;
		foreach (var sibling in siblings)
		{
			if (LocalType(_nodes[sibling].Type) != type) continue;
			if (position == wanted)
			{
				current = sibling;
				return string.Empty;
			}

			position++;
		}

		return $"target not found: no {segment} here, among {position} element(s) of type {type}";
	}

	private sealed class TreeIndex
	{
		public Dictionary<ulong, int> ByHandle { get; } = [];

		public Dictionary<ulong, List<int>> ByParent { get; } = [];

		public List<int> Roots { get; } = [];
	}
}

using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace RoseMcp.XamlDiff;

/// <summary>
/// A minimal XAML diff: parse two versions, match elements by <c>x:Name</c> (falling back to element
/// type and sibling position), and emit the smallest set of edits between them for the live tree to
/// apply. It handles property changes on any element -- named or not -- including attached properties,
/// and detects added and removed children as structural edits carrying the child's markup. A named
/// element is addressed as <c>#name</c>; an unnamed one by a path anchored at its nearest named
/// ancestor (or the root), each segment <c>Type[index]</c> among same-type siblings. Reordering is not
/// detected as a move; the elements' property changes are still diffed in place.
/// </summary>
public static class XamlDiff
{
	private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

	// The value type to materialise for a given property, so an apply side's CreateInstance knows what
	// to build from the string. Brush and Double properties are the reliable, common cases.
	private static readonly Dictionary<string, string> ValueTypes = new(StringComparer.Ordinal)
	{
		["Background"] = "Windows.UI.Xaml.Media.SolidColorBrush",
		["Foreground"] = "Windows.UI.Xaml.Media.SolidColorBrush",
		["BorderBrush"] = "Windows.UI.Xaml.Media.SolidColorBrush",
		["Fill"] = "Windows.UI.Xaml.Media.SolidColorBrush",
		["Stroke"] = "Windows.UI.Xaml.Media.SolidColorBrush",
		["Width"] = "Windows.Foundation.Double",
		["Height"] = "Windows.Foundation.Double",
		["Opacity"] = "Windows.Foundation.Double",
		["FontSize"] = "Windows.Foundation.Double",
		["Margin"] = "Windows.UI.Xaml.Thickness",
		["Padding"] = "Windows.UI.Xaml.Thickness",
		["BorderThickness"] = "Windows.UI.Xaml.Thickness",

		// A single number, so InferValueType would otherwise call it a Double -- which builds fine and
		// then fails at SetProperty. The provider recovers from that by asking the property its own
		// type, but getting it right here means the common case takes no round trip.
		["CornerRadius"] = "Windows.UI.Xaml.CornerRadius",
	};

	public static XamlDiffResult Compute(string oldXaml, string newXaml)
	{
		var edits = new List<XamlEdit>();
		var notes = new List<string>();
		var root = XElement.Parse(newXaml);

		DiffElement(XElement.Parse(oldXaml), root, edits, notes);
		return new XamlDiffResult { Edits = edits, Notes = notes, RootClass = root.Attribute(XName.Get("Class", XamlNamespace))?.Value };
	}

	/// <summary>
	/// Whether <paramref name="markup"/> is something this engine can diff, with the parser's own
	/// reason when it is not.
	/// <para>
	/// Here rather than in the callers so that one parser decides. A caller running its own
	/// <c>XElement.Parse</c> would be answering a slightly different question, and could accept markup
	/// this cannot diff or refuse markup it can.
	/// </para>
	/// <para>
	/// It exists because a continuous apply records what it reads as the baseline for the next one, and
	/// recording markup that does not parse leaves every later apply diffing against something
	/// unparseable -- reporting a parse error about a file the caller has since fixed, with no way to
	/// say so.
	/// </para>
	/// </summary>
	public static bool Parses(string markup, out string? reason)
	{
		try
		{
			XElement.Parse(markup);
			reason = null;

			return true;
		}
		catch (XmlException exception)
		{
			reason = exception.Message;

			return false;
		}
	}

	/// <summary>
	/// Diffs one matched pair of elements, in the order a batch has to run: properties, then children matched or
	/// added, then removals.
	/// <para>
	/// Every address is the element's place in the <em>old</em> markup, because that is what the app holds when the
	/// batch starts and what the provider resolves against. Addressed by the new markup, an unnamed element beside a
	/// removed sibling of its own type takes the sibling's place in the count, and the edit lands on the element
	/// about to be removed and reports success.
	/// </para>
	/// </summary>
	private static void DiffElement(XElement oldElement, XElement newElement, List<XamlEdit> edits, List<string> notes)
	{
		var target = AddressOf(oldElement);
		DiffProperties(target, oldElement, newElement, edits);
		NoteUnappliedText(target, oldElement, newElement, notes);

		var oldChildren = oldElement.Elements().ToList();
		var usedOld = new bool[oldChildren.Count];

		// The children the app holds as the batch runs, which is what an insertion index counts: removals come after
		// every addition, so a child about to go still occupies its place while its siblings are being added. Each
		// entry is an index into oldChildren, or -1 for one this batch added.
		var live = Enumerable.Range(0, oldChildren.Count).Where(i => !IsPropertyElement(oldChildren[i])).ToList();
		var next = 0;
		var reordered = false;

		foreach (var newChild in newElement.Elements())
		{
			// A dotted local name is property-element syntax -- <Page.Resources>, <Grid.RowDefinitions> -- which
			// writes a property and is never a child of anything in the visual tree. So it takes no child position,
			// or an element added after it would be given an index counting something that is not its sibling. And it
			// is not walked into as though it held children, which would produce addresses like
			// `Grid[0]/Grid.Resources[0]/SolidColorBrush[0]` that nothing can resolve.
			if (IsPropertyElement(newChild))
			{
				DiffPropertyElement(oldElement, newChild, oldChildren, usedOld, edits, notes);
				continue;
			}

			var matchIndex = FindMatch(newChild, oldChildren, usedOld);
			if (matchIndex >= 0)
			{
				usedOld[matchIndex] = true;
				var position = live.IndexOf(matchIndex);
				reordered |= position < next;
				next = position + 1;
				DiffElement(oldChildren[matchIndex], newChild, edits, notes);
				continue;
			}

			var markup = newChild.ToString(SaveOptions.DisableFormatting);
			edits.Add(new XamlEdit { Kind = XamlEditKind.AddChild, Target = target, Payload = markup, Index = next });
			live.Insert(next, -1);
			next++;

			// Said rather than left to be discovered. An x:Name belongs to a namescope the markup compiler filled
			// in, and nothing settable at runtime puts an element into one -- so an element added here arrives
			// without its name, and "#thatName" will not find it. Its path will. The surprise would otherwise land
			// later, on a call that looks unrelated.
			if (XamlMaterialiser.NamesAnything(markup))
			{
				notes.Add($"The element added under {target} carries an x:Name, which a live "
					+ "add cannot give it: names come from a namescope the markup compiler built. Address it "
					+ "by its path instead.");
			}

			NoteUnbuilt($"The element added under {target}", newChild, notes);
		}

		if (reordered)
		{
			notes.Add($"The children of {target} are in a different order, and a live edit does not move an element that "
				+ "is already in the app. They keep their old order until the app is built again.");
		}

		// Backwards, because an unnamed element is addressed by its position among its siblings and the apply
		// resolves that position against the *live* collection at the moment the edit runs, so removing a sibling
		// renumbers every sibling after it. Forwards, deleting two adjacent children removes the first and then fails
		// on the second with "no Border[1] here, among 1 element(s) of type Border". Removing the last one first
		// leaves every index a later edit still names untouched, because nothing after it remains to shift.
		for (var i = oldChildren.Count - 1; i >= 0; i--)
		{
			if (usedOld[i]) continue;

			// A property that has gone is not a child that has gone, and asking the tree to remove one would look
			// for an element of that name and not find it.
			if (IsPropertyElement(oldChildren[i]))
			{
				notes.Add($"{oldChildren[i].Name.LocalName} was taken out of {target}. Removing a property written in "
					+ "element form is not applied live.");
				continue;
			}

			edits.Add(new XamlEdit { Kind = XamlEditKind.RemoveChild, Target = AddressOf(oldChildren[i]) });
		}
	}

	private static bool IsPropertyElement(XElement element) => element.Name.LocalName.Contains('.');

	/// <summary>
	/// The property an element's own text sets, for the types whose text is an ordinary property:
	/// <c>&lt;TextBlock&gt;hello&lt;/TextBlock&gt;</c> is <c>Text="hello"</c>. Only the framework's own types, by name,
	/// because a content property is declared on the type and nothing here can load one; text in any other element is
	/// noted as not applied.
	/// </summary>
	private static readonly Dictionary<string, string> TextProperties = new(StringComparer.Ordinal)
	{
		["TextBlock"] = "Text",
		["TextBox"] = "Text",
		["Run"] = "Text",
		["Button"] = "Content",
		["RepeatButton"] = "Content",
		["ToggleButton"] = "Content",
		["HyperlinkButton"] = "Content",
		["CheckBox"] = "Content",
		["RadioButton"] = "Content",
		["Label"] = "Content",
		["ListBoxItem"] = "Content",
		["ListViewItem"] = "Content",
		["ComboBoxItem"] = "Content",
	};

	/// <summary>An element's own text, with whitespace collapsed as XAML collapses it. Empty where it has none.</summary>
	private static string TextOf(XElement element)
	{
		var text = string.Concat(element.Nodes().OfType<XText>().Select(node => node.Value));
		return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
	}

	/// <summary>
	/// The property an element's text stands for and the text itself, or null where the text cannot be sent as one:
	/// there is none, the type is not known, it is mixed with child elements, or it starts with a brace, which an
	/// attribute would read as a markup extension.
	/// </summary>
	private static (string Property, string Text)? TextProperty(XElement element)
	{
		var text = TextOf(element);
		var isPlain = text.Length > 0 && text[0] != '{' && element.Elements().All(IsPropertyElement);
		return isPlain && TextProperties.TryGetValue(element.Name.LocalName, out var property) ? (property, text) : null;
	}

	private static void NoteUnappliedText(string target, XElement oldElement, XElement newElement, List<string> notes)
	{
		var was = TextOf(oldElement);
		var now = TextOf(newElement);
		if (was == now) return;

		var wasProperty = was.Length == 0 || TextProperty(oldElement) is not null;
		var isProperty = now.Length == 0 || TextProperty(newElement) is not null;
		if (wasProperty && isProperty) return;

		notes.Add($"The text inside {target} changed. Text beside other content, or in a type whose content property is "
			+ "not known here, is not applied live.");
	}

	/// <summary>
	/// Says what markup about to be built holds that the build steps leave out, so an element that arrives without its
	/// row definitions, or a control without its text, is explained rather than discovered.
	/// </summary>
	private static void NoteUnbuilt(string what, XElement element, List<string> notes)
	{
		var properties = element.DescendantsAndSelf().Where(IsPropertyElement).Select(property => property.Name.LocalName);
		var texts = element.DescendantsAndSelf()
			.Where(part => !IsPropertyElement(part) && TextOf(part).Length > 0 && TextProperty(part) is null)
			.Select(part => $"the text in {part.Name.LocalName}");
		var skipped = properties.Concat(texts).Distinct(StringComparer.Ordinal).ToList();
		if (skipped.Count == 0) return;

		notes.Add($"{what} is built without {string.Join(", ", skipped)}, which a live edit does not build.");
	}

	/// <summary>
	/// A property written in element form. A resources block is understood; anything else is reported
	/// rather than walked into, because walking in built an address for something that is not an element
	/// and the apply then failed naming a missing element instead of an edit it does not do.
	/// </summary>
	private static void DiffPropertyElement(
		XElement owner,
		XElement newBlock,
		List<XElement> oldChildren,
		bool[] usedOld,
		List<XamlEdit> edits,
		List<string> notes)
	{
		var matchIndex = oldChildren.FindIndex(child => child.Name == newBlock.Name);
		if (matchIndex >= 0) usedOld[matchIndex] = true;

		var oldBlock = matchIndex >= 0 ? oldChildren[matchIndex] : null;

		if (newBlock.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal))
		{
			DiffResources(owner, oldBlock, newBlock, edits, notes);
			return;
		}

		var unchanged = oldBlock is not null
			&& oldBlock.ToString(SaveOptions.DisableFormatting) == newBlock.ToString(SaveOptions.DisableFormatting);

		if (unchanged) return;

		notes.Add($"{newBlock.Name.LocalName} on {AddressOf(owner)} changed, and a property written in element "
			+ "form is not applied live. An element's own attributes and its resources are.");
	}

	/// <summary>
	/// The <c>FrameworkTemplate</c> family, whose content is compiled markup rather than an object
	/// graph.
	/// <para>
	/// A resource is applied by building it out of <c>CreateInstance</c> and <c>AddChild</c> and then
	/// swapping what its key resolves to, and a built template's property chain holds nothing either of
	/// those can put content into: adding to a <c>DataTemplate</c> is refused for exposing no children
	/// collection, and a <c>ControlTemplate</c>'s <c>TargetType</c> cannot be built as a value. So the
	/// family is refused with the reason rather than decomposed into steps that fail inside it, where
	/// the failure is reported against the resource key and reads as the key having been looked up as a
	/// property.
	/// </para>
	/// </summary>
	private static readonly HashSet<string> TemplateTypes = new(StringComparer.Ordinal)
	{
		"ControlTemplate",
		"DataTemplate",
		"ItemContainerTemplate",
		"ItemsPanelTemplate",
	};

	/// <summary>
	/// Resources are keyed rather than positional, so they are matched by <c>x:Key</c> and never by where
	/// they sit -- reordering a dictionary means nothing, and two resources of one type are told apart by
	/// nothing else.
	/// <para>
	/// The whole resource is replaced rather than its attributes edited, because that is the shape of
	/// what the framework offers: <c>ReplaceResource</c> swaps what a key resolves to. Editing the
	/// existing instance's properties would be a different thing with different consequences, since one
	/// brush object can be behind a dozen keys.
	/// </para>
	/// </summary>
	private static void DiffResources(
		XElement owner,
		XElement? oldBlock,
		XElement newBlock,
		List<XamlEdit> edits,
		List<string> notes)
	{
		var before = Keyed(oldBlock);
		var after = Keyed(newBlock);

		foreach (var (key, resource) in after)
		{
			var markup = resource.ToString(SaveOptions.DisableFormatting);

			if (!before.TryGetValue(key, out var was))
			{
				notes.Add($"The resource '{key}' on {AddressOf(owner)} is new. Adding a resource is not applied "
					+ "live yet; changing one that is already there is.");
				continue;
			}

			if (was.ToString(SaveOptions.DisableFormatting) == markup) continue;

			if (TemplateTypes.Contains(resource.Name.LocalName))
			{
				notes.Add($"The resource '{key}' on {AddressOf(owner)} is a {resource.Name.LocalName}, whose content "
					+ "is compiled markup rather than an object graph, so a live edit has nothing to rebuild it "
					+ "from. It reaches the app the next time the app is built.");
				continue;
			}

			NoteUnbuilt($"The resource '{key}' on {AddressOf(owner)}", resource, notes);
			edits.Add(new XamlEdit
			{
				Kind = XamlEditKind.SetResource,
				Target = AddressOf(owner),
				Property = key,
				Payload = markup,
			});
		}

		foreach (var key in before.Keys)
		{
			if (after.ContainsKey(key)) continue;

			notes.Add($"The resource '{key}' was removed from {AddressOf(owner)}. Removing a resource is not "
				+ "applied live yet.");
		}
	}

	/// <summary>
	/// The resources in a block, by their <c>x:Key</c>. A block may hold its resources directly or wrap
	/// them in an explicit <c>ResourceDictionary</c>; both spellings mean the same dictionary, and a
	/// reader that understood only one would silently find no resources in half the markup it met.
	/// </summary>
	private static Dictionary<string, XElement> Keyed(XElement? block)
	{
		var keyed = new Dictionary<string, XElement>(StringComparer.Ordinal);
		if (block is null) return keyed;

		var children = block.Elements().ToList();
		if (children is [{ } only] && only.Name.LocalName == "ResourceDictionary")
		{
			children = only.Elements().ToList();
		}

		foreach (var resource in children)
		{
			if (resource.Attribute(XName.Get("Key", XamlNamespace))?.Value is { } key) keyed[key] = resource;
		}

		return keyed;
	}

	private static void DiffProperties(string target, XElement oldElement, XElement newElement, List<XamlEdit> edits)
	{
		var oldProps = Properties(oldElement);
		var newProps = Properties(newElement);

		foreach (var (property, value) in newProps)
		{
			if (oldProps.TryGetValue(property, out var previous) && previous == value) continue;

			edits.Add(new XamlEdit
			{
				Kind = XamlEditKind.SetProperty,
				Target = target,
				Property = property,
				ValueType = InferValueType(property, value),
				Value = value,
			});
		}

		foreach (var property in oldProps.Keys)
		{
			if (!newProps.ContainsKey(property))
			{
				edits.Add(new XamlEdit { Kind = XamlEditKind.ClearProperty, Target = target, Property = property });
			}
		}
	}

	/// <summary>
	/// Property attributes, including attached (dotted) ones, and an element's own text as the property it sets.
	/// Excludes namespace declarations and <c>x:</c> directives, which are not runtime-settable properties.
	/// </summary>
	internal static Dictionary<string, string> Properties(XElement element)
	{
		var result = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var attribute in element.Attributes())
		{
			if (attribute.IsNamespaceDeclaration) continue;
			if (attribute.Name.Namespace == XamlNamespace) continue;

			result[attribute.Name.LocalName] = attribute.Value;
		}

		if (TextProperty(element) is { } text) result.TryAdd(text.Property, text.Text);

		return result;
	}

	private static int FindMatch(XElement newChild, List<XElement> oldChildren, bool[] used)
	{
		var name = NameOf(newChild);
		if (name is not null)
		{
			for (var i = 0; i < oldChildren.Count; i++)
			{
				if (!used[i] && NameOf(oldChildren[i]) == name) return i;
			}

			return -1; // A named element only matches the same name; otherwise it is genuinely new.
		}

		for (var i = 0; i < oldChildren.Count; i++)
		{
			if (!used[i] && oldChildren[i].Name == newChild.Name && NameOf(oldChildren[i]) is null) return i;
		}

		return -1;
	}

	/// <summary>A named element is <c>#name</c>; an unnamed one is a path anchored at its nearest named ancestor.</summary>
	private static string AddressOf(XElement element)
	{
		if (NameOf(element) is { } named) return $"#{named}";

		var segments = new List<string>();
		var current = element;
		while (current is not null)
		{
			segments.Add(Segment(current));
			if (NameOf(current) is not null) break; // Anchor at the nearest named ancestor.
			current = current.Parent;
		}

		segments.Reverse();
		return string.Join("/", segments);
	}

	private static string Segment(XElement element)
	{
		var name = NameOf(element);
		if (name is not null) return $"#{name}";

		// Counted over the local name rather than the qualified one, because the local name is the only
		// part the live tree has: an element there carries a CLR type name and no XML namespace at all,
		// so an index that separated `local:Border` from `Border` would rest on a distinction the
		// resolver cannot see. It counted the qualified name and printed the local one, so each of those
		// two counted only its own kind and both came out `Border[0]` -- one address for two elements,
		// which resolves to whichever the walk reaches first and reports a successful edit either way.
		// Counting the way the resolver counts is what keeps the two halves in agreement.
		//
		// Property-element syntax needs no special case here: `Grid.RowDefinitions` has a dot in its
		// local name and a type's never does, so it can equal no segment and is passed over.
		var index = element.ElementsBeforeSelf().Count(sibling => sibling.Name.LocalName == element.Name.LocalName);
		return $"{element.Name.LocalName}[{index}]";
	}

	internal static string? NameOf(XElement element)
		=> element.Attribute(XName.Get("Name", XamlNamespace))?.Value ?? element.Attribute("Name")?.Value;

	internal static string InferValueType(string property, string value)
	{
		if (ValueTypes.TryGetValue(property, out var mapped)) return mapped;

		if (value.StartsWith('#') || value.StartsWith("{StaticResource", StringComparison.Ordinal)) return "Windows.UI.Xaml.Media.SolidColorBrush";
		if (double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out _)) return "Windows.Foundation.Double";
		if (bool.TryParse(value, out _)) return "Windows.Foundation.Boolean";
		if (LooksLikeThickness(value)) return "Windows.UI.Xaml.Thickness";

		return string.Empty; // Unknown: the apply side sets it as a string.
	}

	private static bool LooksLikeThickness(string value)
	{
		var parts = value.Split(',');
		return parts.Length is 2 or 4
			&& parts.All(part => double.TryParse(part.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out _));
	}
}

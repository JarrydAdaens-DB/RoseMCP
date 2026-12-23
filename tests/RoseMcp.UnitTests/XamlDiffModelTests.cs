using System.Xml.Linq;

using RoseMcp.XamlDiff;

namespace RoseMcp.UnitTests;

/// <summary>
/// The diff run against a model of an app rather than read as a list: random pairs of markup, the edits carried out
/// the way a tap carries them out, and the tree that results compared with the markup that was asked for.
/// <para>
/// An edit is right only in the place it lands, and where it lands depends on the edits before it in the batch, so
/// asserting single edits misses the faults that matter: an address that names the sibling about to be removed, an
/// index counted against a list the app does not hold yet. Both report success in a real app.
/// </para>
/// </summary>
public sealed class XamlDiffModelTests
{
	private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

	[Test]
	public void Applying_the_edits_to_the_old_tree_makes_the_new_one()
	{
		var reordered = 0;
		for (var seed = 0; seed < 4000; seed++)
		{
			var random = new Random(seed);
			var was = Element(random, "Grid", depth: 3, new Names(random));
			var now = Changed(random, was);

			var diff = RoseMcp.XamlDiff.XamlDiff.Compute(was.ToString(), now.ToString());

			// The one difference a live edit cannot make, and it says so.
			if (diff.Notes.Any(note => note.Contains("different order", StringComparison.Ordinal)))
			{
				reordered++;
				continue;
			}

			var live = XElement.Parse(was.ToString());
			foreach (var edit in diff.Edits) Apply(live, edit);

			Text(live).ShouldBe(Text(now), $"seed {seed}: {string.Join(" | ", diff.Edits.Select(edit => $"{edit.Kind} {edit.Target} {edit.Property} {edit.Index}"))}\nfrom {was}\nto {now}");
		}

		reordered.ShouldBeLessThan(2000, "most pairs have to be compared for this to prove anything");
	}

	private static void Apply(XElement live, XamlEdit edit)
	{
		var target = Resolve(live, edit.Target);
		switch (edit.Kind)
		{
			case XamlEditKind.SetProperty:
				target.SetAttributeValue(edit.Property!, edit.Value);
				break;
			case XamlEditKind.ClearProperty:
				target.SetAttributeValue(edit.Property!, null);
				break;
			case XamlEditKind.RemoveChild:
				target.Remove();
				break;
			case XamlEditKind.AddChild:
				var added = XElement.Parse(edit.Payload!);
				added.AddAnnotation(new Added());
				var siblings = target.Elements().ToList();
				if (edit.Index!.Value == siblings.Count) target.Add(added);
				else siblings[edit.Index.Value].AddBeforeSelf(added);
				break;
			default:
				throw new InvalidOperationException($"unexpected {edit.Kind}");
		}
	}

	// As a tap resolves: against the tree the batch began with, less what it removed and without what it added.
	private static XElement Resolve(XElement live, string address)
	{
		XElement? current = null;
		foreach (var segment in address.Split('/'))
		{
			if (segment[0] == '#')
			{
				current = live.DescendantsAndSelf().Single(element => element.Annotation<Added>() is null && (string?)element.Attribute(X + "Name") == segment[1..]
					&& !element.Ancestors().Any(ancestor => ancestor.Annotation<Added>() is not null));
				continue;
			}

			var open = segment.IndexOf('[');
			var candidates = current is null ? [live] : current.Elements().Where(element => element.Annotation<Added>() is null);
			current = candidates.Where(element => element.Name.LocalName == segment[..open]).ElementAt(int.Parse(segment[(open + 1)..^1]));
		}

		return current!;
	}

	private static XElement Element(Random random, string type, int depth, Names names)
	{
		var element = new XElement(type);
		if (random.Next(3) == 0) element.SetAttributeValue(X + "Name", names.Next());
		if (random.Next(2) == 0) element.SetAttributeValue("Width", random.Next(9));

		var children = depth == 0 ? 0 : random.Next(4);
		for (var i = 0; i < children; i++) element.Add(Element(random, Type(random), depth - 1, names));

		return element;
	}

	private static XElement Changed(Random random, XElement was)
	{
		var now = XElement.Parse(was.ToString());
		var names = new Names(random, "added");
		for (var change = random.Next(1, 5); change > 0; change--)
		{
			var all = now.DescendantsAndSelf().ToList();
			var picked = all[random.Next(all.Count)];
			switch (random.Next(4))
			{
				case 0:
					picked.SetAttributeValue("Width", random.Next(10, 99));
					break;
				case 1:
					picked.SetAttributeValue("Width", null);
					break;
				case 2 when picked.Parent is not null:
					picked.Remove();
					break;
				default:
					var added = Element(random, Type(random), 1, names);
					if (picked.Parent is null || random.Next(2) == 0) picked.AddFirst(added);
					else picked.AddAfterSelf(added);
					break;
			}
		}

		return now;
	}

	private static string Type(Random random) => random.Next(2) == 0 ? "Border" : "Panel";

	private static string Text(XElement element)
	{
		var attributes = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration)
			.OrderBy(attribute => attribute.Name.LocalName, StringComparer.Ordinal).Select(attribute => $"{attribute.Name.LocalName}={attribute.Value}");
		return $"{element.Name.LocalName}({string.Join(",", attributes)})[{string.Concat(element.Elements().Select(Text))}]";
	}

	private sealed class Added;

	private sealed class Names(Random random, string prefix = "n")
	{
		private int _next = random.Next(5);

		public string Next() => prefix + _next++;
	}
}

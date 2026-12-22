using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// Applies one batch of live-edit commands to the app: setting a property, clearing one, building an instance,
/// attaching it, removing one, and replacing a keyed resource. The WPF form of the native taps' <c>tap_edits.h</c>,
/// command for command and status for status where WPF has the same thing to say.
/// <para>
/// This is the half of the tap that changes somebody else's running app, and the asymmetry that follows is why
/// every command reports its own outcome. A read can be retried; a batch cannot -- sending it twice puts a second
/// copy of everything it adds into the app -- so a command that fails never stops the ones after it, and the batch
/// never reports only its own success.
/// </para>
/// <para>
/// Targets resolve against one tree snapshot, read as the batch begins, exactly as the native taps resolve against
/// the node list they hold. Not re-read after an add: WPF shows an added child in the visual tree at once, so a
/// fresh read would renumber the siblings an older markup address counts, and the removal the same diff emits
/// would land on the element just added. A removal is forgotten from the snapshot at once instead, descendants
/// included, so the next command in the batch cannot resolve to something the app has let go. A path is walked
/// through the logical tree before the snapshot, because a diff counts markup and markup is the logical tree; the
/// elements this batch attached are left out of that count for the same reason the snapshot is not re-read.
/// </para>
/// <para>
/// Runs on one dispatcher, the one that owns the first element the batch names, and touches nothing on another:
/// a WPF object answers only on the thread that made it, and a slot is built before any parent is known. Instances
/// built into slots are held strongly until the batch ends, because a handle is weak and an element nothing has
/// attached yet is otherwise free to be collected between its creation and its attach.
/// </para>
/// </summary>
internal sealed class TapEdits(TapTree tree, Dispatcher? dispatcher)
{
	/// <summary>
	/// Whether an add or a removal may use a single-child slot -- a <see cref="Decorator"/>'s <c>Child</c>, a
	/// <see cref="ContentControl"/>'s <c>Content</c> -- where the native taps accept only a collection. On, because
	/// a <c>Border</c> holding one element is the commonest shape in WPF markup and an add that built one would
	/// otherwise fail on its first nested child; an add never replaces what a slot already holds.
	/// </summary>
	public static bool SingleChildSlots { get; set; } = true;

	private const string Applied = "applied";

	private readonly List<object> _built = [];
	private readonly HashSet<object> _attached = new(ReferenceEqualityComparer.Instance);
	private readonly List<TapChange> _changes = [];

	/// <summary>The property changes this batch made on elements already in the app, in order. What the change marks draw.</summary>
	public IReadOnlyList<TapChange> Changes => _changes;

	/// <summary>
	/// Runs the batch and returns one <see cref="TapRows.ApplyResult"/> row per command, each followed by a newline,
	/// in the order given. Must run on the batch's dispatcher.
	/// </summary>
	public string Apply(IReadOnlyList<TapApplyCommand> commands)
	{
		TapLog.Write($"Applying {commands.Count} command(s).");

		// Slots live for one batch: a slot surviving into the next would let one batch's half-built element be
		// reached by another's command.
		tree.ClearSlots();
		_changes.Clear();

		var rows = new StringBuilder();
		foreach (var command in commands)
		{
			ulong handle = 0;
			var old = string.Empty;
			string status;
			try
			{
				status = command.Op switch
				{
					TapCommands.SetProperty => SetProperty(command, out handle, out old),
					TapCommands.ClearProperty => ClearProperty(command, out handle, out old),
					TapCommands.RemoveChild => RemoveChild(command, out handle),
					TapCommands.CreateInstance => Create(command, out handle),
					TapCommands.AddChild => AddChild(command, out handle),
					TapCommands.ReplaceResource => ReplaceResource(command, out handle),
					_ => "unsupported op",
				};
			}
			catch (Exception exception)
			{
				// The app threw from inside a property's change handler, a converter or a constructor. The command
				// failed; the batch goes on, and the app does not die of it.
				status = $"{command.Op} failed: {exception.GetType().Name}: {exception.Message}";
			}

			// A property that changed on an element already in the app is what the person is shown. One set on an
			// element this batch built is not: the element is the change.
			var onLiveElement = handle != 0 && !TapTree.IsSlot(command.Target);
			var propertyChanged = command.Op is TapCommands.SetProperty or TapCommands.ClearProperty;
			if (status == Applied && propertyChanged && onLiveElement)
			{
				var now = command.Op == TapCommands.SetProperty ? command.Value : string.Empty;
				_changes.Add(new TapChange(handle, command.Property, old, now, DateTime.Now));
			}

			if (status != Applied) TapLog.Write($"  {command.Op} {command.Target} {command.Property}: {status}");

			rows.Append(TapRows.ApplyResult(command, status, handle, old)).Append('\n');
		}

		_built.Clear();
		_attached.Clear();
		return rows.ToString();
	}

	/// <summary>
	/// The dispatcher a batch runs on: the one owning the first element it names that is not a slot, else the
	/// app's main one. Asked before the batch runs, from any thread.
	/// </summary>
	public static Dispatcher? DispatcherFor(TapTree tree, IReadOnlyList<TapApplyCommand> commands)
	{
		foreach (var command in commands)
		{
			if (command.Op == TapCommands.CreateInstance || TapTree.IsSlot(command.Target)) continue;
			if (tree.Resolve(command.Target, out var handle).Length > 0) continue;

			if (TapHandles.Resolve(handle) is DispatcherObject { Dispatcher: { } owner }) return owner;
		}

		return UiThread.Main;
	}

	// The hint is tried first, because it carries intent the runtime does not have (a colour meant as a
	// SolidColorBrush), and the property's own converter is the fallback, because it is a fact rather than a guess.
	private string SetProperty(TapApplyCommand command, out ulong handle, out string old)
	{
		old = string.Empty;
		var unresolved = Resolve(command.Target, out handle, out var target);
		if (unresolved.Length > 0) return unresolved;

		if (target is not DependencyObject element) return "property not found";
		if (TapTypes.Property(element, command.Property, tree.QualifiedTypesNamed(OwnerOf(command.Property))) is not { } property)
		{
			return "property not found";
		}

		old = Rendered(element, property);
		if (property.ReadOnly) return ReadOnly(property);

		var value = command.Value;
		if (MarkupExtension(value) is { } extension) return SetFromExtension(element, property, extension);

		object? converted;
		Type convertedAs;
		try
		{
			converted = TapTypes.Convert(element, property, command.ValueType, Unescaped(value), out convertedAs);
		}
		catch (FormatException exception)
		{
			return $"cannot convert '{value}' to {property.PropertyType.Name}: {exception.Message}";
		}

		try
		{
			element.SetValue(property, converted);
		}
		catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
		{
			return $"SetValue({convertedAs.Name}) failed: {exception.Message}";
		}

		return Applied;
	}

	private string ClearProperty(TapApplyCommand command, out ulong handle, out string old)
	{
		old = string.Empty;
		var unresolved = Resolve(command.Target, out handle, out var target);
		if (unresolved.Length > 0) return unresolved;

		if (target is not DependencyObject element) return "property not found";
		if (TapTypes.Property(element, command.Property, tree.QualifiedTypesNamed(OwnerOf(command.Property))) is not { } property)
		{
			return "property not found";
		}

		old = Rendered(element, property);
		if (property.ReadOnly) return ReadOnly(property);

		try
		{
			element.ClearValue(property);
		}
		catch (InvalidOperationException exception)
		{
			return $"ClearValue failed: {exception.Message}";
		}

		return Applied;
	}

	// The command names the child, because that is what a diff knows: the element is in the old markup and not in
	// the new one. Where it sits is read off the live element rather than carried in the command, because a markup
	// index and a live position are not always the same number, and it is the live one that is about to change.
	private string RemoveChild(TapApplyCommand command, out ulong handle)
	{
		var unresolved = Resolve(command.Target, out handle, out var target);
		if (unresolved.Length > 0) return unresolved;

		if (target is not DependencyObject child) return "cannot remove: it has no parent in the tree";

		var parent = LogicalTreeHelper.GetParent(child) ?? (child is Visual ? VisualTreeHelper.GetParent(child) : null);
		if (parent is null) return "cannot remove: it has no parent in the tree";

		if (!RemoveFrom(parent, child)) return "cannot remove: it is not in any collection its parent exposes";

		// Forgotten from the snapshot at once, descendants included, so the next command in this batch cannot
		// resolve an address to the element just removed or to anything inside it.
		tree.ForgetSubtree(handle);
		return Applied;
	}

	private static bool RemoveFrom(DependencyObject parent, DependencyObject child)
	{
		switch (parent)
		{
			case Panel { IsItemsHost: false } panel when child is UIElement element && panel.Children.Contains(element):
				panel.Children.Remove(element);
				return true;

			case Panel { IsItemsHost: true } host when ItemsControl.GetItemsOwner(host) is { } owner:
				return RemoveFrom(owner, child);

			case ItemsControl { ItemsSource: null } items when items.Items.Contains(child):
				items.Items.Remove(child);
				return true;

			case Decorator decorator when SingleChildSlots && ReferenceEquals(decorator.Child, child):
				decorator.Child = null;
				return true;

			case ContentControl content when SingleChildSlots && ReferenceEquals(content.Content, child):
				content.Content = null;
				return true;

			default:
				return false;
		}
	}

	// Builds an instance and keeps it in a slot for the rest of this batch, attached to nothing.
	private string Create(TapApplyCommand command, out ulong handle)
	{
		handle = 0;
		if (command.Property.Length == 0) return "cannot build: no type was named";

		var type = TapTypes.Find(command.Property, tree.QualifiedTypesNamed(command.Property));
		if (type is null) return $"cannot build: no type named {command.Property} is loaded in the app";

		var constructor = type.GetConstructor(Type.EmptyTypes);
		if (type.IsAbstract || constructor is null) return $"cannot build: {type.FullName} has no public parameterless constructor";

		object instance;
		try
		{
			instance = constructor.Invoke(null);
		}
		catch (TargetInvocationException exception)
		{
			return $"CreateInstance({type.FullName}) failed: {exception.InnerException?.Message ?? exception.Message}";
		}

		_built.Add(instance);
		handle = TapHandles.For(instance);
		tree.Bind(command.Target, handle);
		return Applied;
	}

	// Puts a built instance into its new parent. Refused rather than guessed at where the parent has nowhere to
	// put a child: a Border's content is its Child, and one already holding something is not given a second.
	private string AddChild(TapApplyCommand command, out ulong handle)
	{
		var unresolvedParent = Resolve(command.Target, out handle, out var parent);
		if (unresolvedParent.Length > 0) return unresolvedParent;

		var unresolvedChild = Resolve(command.Arg, out _, out var child);
		if (unresolvedChild.Length > 0) return unresolvedChild;

		if (parent is Panel { IsItemsHost: true } host && ItemsControl.GetItemsOwner(host) is { } itemsOwner) parent = itemsOwner;

		switch (parent)
		{
			case Panel panel:
				if (child is not UIElement element) return $"cannot add: a {child!.GetType().Name} is not a UIElement, and a panel holds only those";

				panel.Children.Insert(Math.Clamp(command.Index, 0, panel.Children.Count), element);
				_attached.Add(element);
				return Applied;

			case ItemsControl { ItemsSource: not null }:
				return "cannot add: its items come from ItemsSource, which a live edit does not add to";

			case ItemsControl items:
				items.Items.Insert(Math.Clamp(command.Index, 0, items.Items.Count), child);
				_attached.Add(child!);
				return Applied;

			case Decorator decorator when SingleChildSlots:
				if (child is not UIElement content) return $"cannot add: a {child!.GetType().Name} is not a UIElement, and a {parent.GetType().Name}'s Child holds only those";
				if (decorator.Child is not null) return $"cannot add: its Child already holds a {decorator.Child.GetType().Name}, and a {parent.GetType().Name} holds one";

				decorator.Child = content;
				_attached.Add(content);
				return Applied;

			case ContentControl control when SingleChildSlots:
				if (control.Content is not null) return $"cannot add: its Content is already set, and a {parent.GetType().Name} holds one";

				control.Content = child;
				_attached.Add(child!);
				return Applied;

			default:
				var collections = CollectionsOf(parent!);
				return collections.Length == 0
					? "cannot add: its parent exposes no children collection"
					: $"cannot add: its parent exposes no children collection (it has {collections})";
		}
	}

	// Swaps what a key in an element's resource dictionary resolves to. What uses the key through DynamicResource
	// follows; what used it through StaticResource took the value once, when it was built, and keeps it.
	private string ReplaceResource(TapApplyCommand command, out ulong handle)
	{
		var unresolvedOwner = Resolve(command.Target, out handle, out var owner);
		if (unresolvedOwner.Length > 0) return unresolvedOwner;

		var unresolvedValue = Resolve(command.Arg, out _, out var value);
		if (unresolvedValue.Length > 0) return unresolvedValue;

		var resources = owner switch
		{
			FrameworkElement element => element.Resources,
			FrameworkContentElement content => content.Resources,
			_ => null,
		};

		if (resources is null) return "cannot replace: that element has no Resources dictionary";
		if (command.Property.Length == 0) return "cannot replace: no key was given";

		resources[command.Property] = value;
		return Applied;
	}

	// A target resolved to exactly one live object on this batch's dispatcher, or the reason it was not.
	//
	// A path is walked through the logical tree first and the snapshot's visual tree after. Every path an apply
	// carries was counted by the diff over markup, and markup's structure is WPF's logical tree: a window's content,
	// a panel's children, an items control's items, a border's child. The visual tree puts a control's template
	// between those -- a window's chrome above its content, a button's template Border beside the Border its markup
	// holds -- so a markup path walked visually either misses or, worse, lands on a template part of the same type
	// and reports success. The visual walk stays as the fallback, for a path a live tree read handed out.
	//
	// An unnamed root is also found by a type the app's own root derives from, because markup's root is
	// <Window x:Class=...> while the live root is the app's subclass, MainWindow, which counts under its own name.
	private string Resolve(string target, out ulong handle, out object? resolved)
	{
		resolved = null;
		handle = 0;
		var rewritten = RootByBaseType(target);
		var isPath = !TapTree.IsSlot(target) && (target.Contains('/') || target.Contains('['));

		var logical = isPath ? ResolveLogically(rewritten ?? target) : null;
		if (logical is not null)
		{
			handle = TapHandles.For(logical);
		}
		else
		{
			var unresolved = tree.Resolve(target, out handle);
			if (unresolved.Length > 0 && rewritten is not null) unresolved = tree.Resolve(rewritten, out handle);
			if (unresolved.Length > 0) return unresolved;
		}

		resolved = logical ?? TapHandles.Resolve(handle);
		if (resolved is null) return "target not found: the element it names has left the app";

		var elsewhere = resolved is DispatcherObject { Dispatcher: { } owner } && dispatcher is not null && owner != dispatcher;
		if (elsewhere) return $"target is on another UI thread: {((DispatcherObject)resolved).Dispatcher.Thread.ManagedThreadId}";

		return string.Empty;
	}

	// Window[0]/... where no root is a Window by local name, but a root derives from one: the same path with the
	// first segment spelled as that root is counted. Null where the target is not shaped so, or nothing matches.
	private string? RootByBaseType(string target)
	{
		if (TapTree.IsSlot(target) || target.StartsWith('#')) return null;

		var slash = target.IndexOf('/');
		var first = slash < 0 ? target : target[..slash];
		var open = first.IndexOf('[');
		if (open <= 0 || !first.EndsWith(']')) return null;
		if (!int.TryParse(first[(open + 1)..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var wanted)) return null;

		var baseName = first[..open];
		var roots = tree.Nodes.Where(node => node.Parent == 0).OrderBy(node => node.ChildIndex).ToList();
		if (roots.Any(root => TapTree.LocalType(root.Type) == baseName)) return null;

		var position = 0;
		foreach (var root in roots)
		{
			if (TapHandles.Resolve(root.Handle) is not { } live || !DerivesFrom(live.GetType(), baseName)) continue;
			if (position++ != wanted) continue;

			var local = TapTree.LocalType(root.Type);
			var index = roots.TakeWhile(other => other != root).Count(other => TapTree.LocalType(other.Type) == local);
			var rest = slash < 0 ? string.Empty : target[slash..];
			return $"{local}[{index}]{rest}";
		}

		return null;
	}

	// A markup path walked through the logical tree, counting as the diff counts: Type[i] is the i-th logical child
	// whose local type name is Type, and #name is looked up in the snapshot's name index wherever it appears. The
	// first segment counts among the snapshot's roots. Elements this batch attached are not counted, for the reason
	// the snapshot is not re-read after an add: the old markup the removals were addressed in never had them. Null
	// where any step misses, which sends the caller to the visual walk and its own words for the miss.
	private object? ResolveLogically(string path)
	{
		var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
		object? current = null;

		for (var s = 0; s < segments.Length; s++)
		{
			var segment = segments[s];
			if (segment[0] == '#')
			{
				if (tree.Resolve(segment, out var named).Length > 0) return null;

				current = TapHandles.Resolve(named);
				if (current is null) return null;

				continue;
			}

			var open = segment.IndexOf('[');
			if (open <= 0 || !segment.EndsWith(']')) return null;
			if (!int.TryParse(segment[(open + 1)..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var wanted)) return null;

			var type = segment[..open];
			var siblings = s == 0
				? tree.Nodes.Where(node => node.Parent == 0).OrderBy(node => node.ChildIndex).Select(node => TapHandles.Resolve(node.Handle))
				: current is DependencyObject parent ? LogicalTreeHelper.GetChildren(parent).Cast<object?>() : [];

			current = siblings
				.OfType<DependencyObject>()
				.Where(sibling => !_attached.Contains(sibling) && TapTree.LocalType(sibling.GetType().Name) == type)
				.Skip(wanted)
				.FirstOrDefault();

			if (current is null) return null;
		}

		return current;
	}

	private static bool DerivesFrom(Type type, string baseName)
	{
		for (var current = type.BaseType; current is not null; current = current.BaseType)
		{
			if (current.Name == baseName) return true;
		}

		return false;
	}

	// {x:Null}, {StaticResource key} and {DynamicResource key} are applied; any other extension is refused by name,
	// because handing "{Binding Path}" to a converter would fail with a message about the text rather than the
	// extension. "{}" escapes a literal brace, as XAML reads it.
	private static string SetFromExtension(DependencyObject element, DependencyProperty property, (string Name, string Argument) extension)
	{
		switch (extension.Name)
		{
			case "x:Null":
			case "Null":
				if (property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null)
				{
					return $"cannot convert '{{x:Null}}' to {property.PropertyType.Name}: it is a value type";
				}

				element.SetValue(property, null);
				return Applied;

			case "StaticResource":
				var found = element switch
				{
					FrameworkElement framework => framework.TryFindResource(extension.Argument),
					FrameworkContentElement content => content.TryFindResource(extension.Argument),
					_ => Application.Current?.TryFindResource(extension.Argument),
				};

				if (found is null) return $"cannot resolve {{StaticResource {extension.Argument}}}: no resource of that key is in reach of the element";
				if (!property.PropertyType.IsInstanceOfType(found))
				{
					return $"cannot convert '{{StaticResource {extension.Argument}}}' to {property.PropertyType.Name}: the resource is a {found.GetType().Name}";
				}

				element.SetValue(property, found);
				return Applied;

			case "DynamicResource":
				switch (element)
				{
					case FrameworkElement framework:
						framework.SetResourceReference(property, extension.Argument);
						return Applied;
					case FrameworkContentElement content:
						content.SetResourceReference(property, extension.Argument);
						return Applied;
					default:
						return $"cannot set {{DynamicResource {extension.Argument}}}: a {element.GetType().Name} cannot hold a resource reference";
				}

			default:
				return $"cannot set {{{extension.Name}}}: a live edit applies {{StaticResource}}, {{DynamicResource}} and {{x:Null}}, and no other markup extension";
		}
	}

	private static (string Name, string Argument)? MarkupExtension(string value)
	{
		var isExtension = value.Length > 1 && value[0] == '{' && value[^1] == '}' && !value.StartsWith("{}", StringComparison.Ordinal);
		if (!isExtension) return null;

		var body = value[1..^1].Trim();
		var space = body.IndexOf(' ');
		var name = space < 0 ? body : body[..space];
		var argument = space < 0 ? string.Empty : body[(space + 1)..].Trim();

		const string ResourceKey = "ResourceKey=";
		if (argument.StartsWith(ResourceKey, StringComparison.Ordinal)) argument = argument[ResourceKey.Length..].Trim();

		return (name, argument);
	}

	private static string Unescaped(string value) => value.StartsWith("{}", StringComparison.Ordinal) ? value[2..] : value;

	private static string Rendered(DependencyObject element, DependencyProperty property) =>
		TapValueText.Render(element.GetValue(property), out _) ?? string.Empty;

	private static string ReadOnly(DependencyProperty property) =>
		$"read-only: {property.OwnerType.Name}.{property.Name} is a read-only dependency property";

	private static string OwnerOf(string property)
	{
		var dot = property.LastIndexOf('.');
		return dot < 0 ? string.Empty : property[..dot];
	}

	// The collection-valued public properties of an element that is not a panel or an items control, for a refusal
	// to say what it saw rather than only that it failed.
	private static string CollectionsOf(object parent) => string.Join(", ", parent.GetType()
		.GetProperties(BindingFlags.Public | BindingFlags.Instance)
		.Where(property => typeof(IList).IsAssignableFrom(property.PropertyType) && property.GetIndexParameters().Length == 0)
		.Select(property => property.Name)
		.Distinct(StringComparer.Ordinal)
		.Order(StringComparer.Ordinal));
}

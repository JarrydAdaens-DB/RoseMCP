using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
	private const string Applied = "applied";

	private readonly List<object> _built = [];
	private readonly HashSet<object> _attached = new(ReferenceEqualityComparer.Instance);
	private readonly List<TapChange> _changes = [];

	// The slots something failed to build into, each with the first reason. An add or a resource replacement made from
	// one is refused: a half-built element in the app reads as a success on screen and a failure in the reply, and
	// asking again adds a second.
	private readonly Dictionary<string, string> _failed = new(StringComparer.Ordinal);

	// Removals already settled by the add that took their place, by position in the batch, with the row's answer.
	private readonly Dictionary<int, (string Status, ulong Handle)> _settled = [];

	private IReadOnlyList<TapApplyCommand> _commands = [];
	private int _position;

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
		_failed.Clear();
		_settled.Clear();
		_commands = commands;

		var rows = new StringBuilder();
		for (_position = 0; _position < commands.Count; _position++)
		{
			var command = commands[_position];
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

			if (status != Applied && TapTree.IsSlot(command.Target)) _failed.TryAdd(command.Target, status);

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

			ulong handle;
			if (ClassRoot(command.Target) is { } wanted)
			{
				if (RootOfClass(tree, wanted.Class, out handle).Length > 0) continue;
			}
			else if (tree.Resolve(RootByBaseType(tree, command.Target) ?? command.Target, out handle).Length > 0)
			{
				continue;
			}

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
			return NoProperty(element, command.Property);
		}

		old = Rendered(element, property);
		if (property.ReadOnly) return ReadOnly(property);

		var value = command.Value;
		if (MarkupExtension(value) is { } extension) return SetFromExtension(command.Target, element, property, extension);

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
			SetLocal(element, property, converted);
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
		if (_settled.TryGetValue(_position, out var settled))
		{
			handle = settled.Handle;
			return settled.Status;
		}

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

			case Decorator decorator when ReferenceEquals(decorator.Child, child):
				decorator.Child = null;
				return true;

			case ContentControl content when ReferenceEquals(content.Content, child):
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
	// put a child, or where any part of the instance was not built.
	private string AddChild(TapApplyCommand command, out ulong handle)
	{
		var unresolvedParent = Resolve(command.Target, out handle, out var parent);
		if (unresolvedParent.Length > 0) return unresolvedParent;

		if (parent is Panel { IsItemsHost: true } host && ItemsControl.GetItemsOwner(host) is { } itemsOwner) parent = itemsOwner;

		// A Border's Child and a ContentControl's Content hold one element, so markup that swaps it arrives as an add
		// into a full slot and a removal after it. Taken one at a time the add is refused and the removal then leaves
		// the slot empty, so the two are settled together here: the new child takes the old one's place, or the old
		// one stays.
		var occupant = parent switch
		{
			Decorator decorator => decorator.Child,
			ContentControl control => control.Content,
			_ => null,
		};
		var removal = occupant is null ? -1 : RemovalOf(occupant);

		string status;
		try
		{
			status = Attach(command, parent, occupant is not null && removal < 0 ? occupant : null);
		}
		catch when (removal >= 0)
		{
			Keep(parent!, occupant!, removal);
			throw;
		}

		if (removal < 0) return status;

		if (status != Applied)
		{
			Keep(parent!, occupant!, removal);
			return status;
		}

		var gone = TapHandles.For(occupant!);
		tree.ForgetSubtree(gone);
		_settled[removal] = (Applied, gone);
		return Applied;
	}

	private string Attach(TapApplyCommand command, object? parent, object? inTheWay)
	{
		if (_failed.ContainsKey(command.Arg)) return "not added: part of it could not be built";

		var unresolvedChild = Resolve(command.Arg, out _, out var child);
		if (unresolvedChild.Length > 0) return unresolvedChild;

		switch (parent)
		{
			case Panel panel:
				if (child is not UIElement element) return $"cannot add: a {child!.GetType().Name} is not a UIElement, and a panel holds only those";

				panel.Children.Insert(Math.Clamp(command.Index, 0, panel.Children.Count), element);
				break;

			case ItemsControl { ItemsSource: not null }:
				return "cannot add: its items come from ItemsSource, which a live edit does not add to";

			case ItemsControl items:
				items.Items.Insert(Math.Clamp(command.Index, 0, items.Items.Count), child);
				break;

			case Decorator decorator:
				if (child is not UIElement content) return $"cannot add: a {child!.GetType().Name} is not a UIElement, and a {parent.GetType().Name}'s Child holds only those";
				if (inTheWay is not null) return $"cannot add: its Child already holds a {inTheWay.GetType().Name}, and a {parent.GetType().Name} holds one";

				decorator.Child = content;
				break;

			case ContentControl control:
				if (inTheWay is not null) return $"cannot add: its Content is already set, and a {parent.GetType().Name} holds one";

				control.Content = child;
				break;

			default:
				var collections = CollectionsOf(parent!);
				return collections.Length == 0
					? "cannot add: its parent exposes no children collection"
					: $"cannot add: its parent exposes no children collection (it has {collections})";
		}

		_attached.Add(child!);
		return Applied;
	}

	// Where later in the batch an element is removed, or -1. Resolved now, while the element is still where its
	// address says.
	private int RemovalOf(object element)
	{
		for (var i = _position + 1; i < _commands.Count; i++)
		{
			if (_commands[i].Op != TapCommands.RemoveChild) continue;
			if (Resolve(_commands[i].Target, out _, out var target).Length == 0 && ReferenceEquals(target, element)) return i;
		}

		return -1;
	}

	// The occupant of a single-child slot stays because what was to replace it did not go in.
	private void Keep(object parent, object occupant, int removal)
	{
		if (parent is Decorator decorator && !ReferenceEquals(decorator.Child, occupant)) decorator.Child = (UIElement)occupant;
		if (parent is ContentControl control && !ReferenceEquals(control.Content, occupant)) control.Content = occupant;

		_settled[removal] = ("not removed: what was to take its place was not added", TapHandles.For(occupant));
	}

	// Swaps what a key in an element's resource dictionary resolves to. What uses the key through DynamicResource
	// follows; what used it through StaticResource took the value once, when it was built, and keeps it.
	private string ReplaceResource(TapApplyCommand command, out ulong handle)
	{
		var unresolvedOwner = Resolve(command.Target, out handle, out var owner);
		if (unresolvedOwner.Length > 0) return unresolvedOwner;

		if (_failed.ContainsKey(command.Arg)) return "not replaced: part of the new resource could not be built";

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
	// Markup that declares a class is addressed under it, and then only an element of that class will do as the root:
	// the edited file's window may be closed while another is open.
	private string Resolve(string target, out ulong handle, out object? resolved)
	{
		resolved = null;
		handle = 0;

		if (ClassRoot(target) is { } wanted)
		{
			var missing = InClass(wanted.Class, wanted.Below, out handle, out resolved);
			return missing.Length > 0 ? missing : OnThisThread(resolved!);
		}

		var path = RootByBaseType(tree, target) ?? target;
		var isPath = !TapTree.IsSlot(path) && (path.Contains('/') || path.Contains('['));

		resolved = isPath ? ResolveLogically(null, path) : null;
		if (resolved is not null)
		{
			handle = TapHandles.For(resolved);
			return OnThisThread(resolved);
		}

		var unresolved = tree.Resolve(path, out handle);
		if (unresolved.Length > 0) return unresolved;

		resolved = TapHandles.Resolve(handle);
		return resolved is null ? "target not found: the element it names has left the app" : OnThisThread(resolved);
	}

	private string OnThisThread(object resolved)
	{
		var elsewhere = resolved is DispatcherObject { Dispatcher: { } owner } && dispatcher is not null && owner != dispatcher;
		return elsewhere ? $"target is on another UI thread: {((DispatcherObject)resolved).Dispatcher.Thread.ManagedThreadId}" : string.Empty;
	}

	// App.SettingsWindow[*]/rest, as the host spells an address in markup whose root declares a class.
	private static (string Class, string Below)? ClassRoot(string target)
	{
		const string Any = "[*]";
		var end = target.IndexOf(Any, StringComparison.Ordinal);
		if (end <= 0) return null;

		var rest = target[(end + Any.Length)..];
		return (target[..end], rest.TrimStart('/'));
	}

	// The one live element of a class. A user control's markup is found this way too, wherever in the tree it sits.
	// Several are refused, because markup is one file and the edit would have to pick one of them.
	private static string RootOfClass(TapTree tree, string className, out ulong handle)
	{
		var live = tree.Nodes.Where(node => node.Type == className).ToList();
		handle = live.Count == 1 ? live[0].Handle : 0;

		return live.Count switch
		{
			0 => $"target not found: no {className}, the class this markup declares, is on screen in the app",
			1 => string.Empty,
			_ => $"target ambiguous: {live.Count} {className} are on screen, and a live edit changes one of them, so show only the one you mean",
		};
	}

	private string InClass(string className, string rest, out ulong handle, out object? resolved)
	{
		resolved = null;
		var missing = RootOfClass(tree, className, out handle);
		if (missing.Length > 0) return missing;

		if (TapHandles.Resolve(handle) is not { } root) return "target not found: the element it names has left the app";

		resolved = root;
		if (rest.Length == 0) return string.Empty;

		resolved = ResolveLogically(root, rest);
		if (resolved is null)
		{
			handle = 0;
			return $"target not found: no {rest} in the {className} on screen";
		}

		handle = TapHandles.For(resolved);
		return string.Empty;
	}

	// Window[0]/... in markup with no class, where no root is a Window by local name but exactly one derives from it:
	// the same path with the first segment spelled as that root is counted. Null where the target is not shaped so,
	// or where nothing or more than one thing matches, since which of several windows was meant is not known.
	private static string? RootByBaseType(TapTree tree, string target)
	{
		if (TapTree.IsSlot(target) || target.StartsWith('#')) return null;

		var slash = target.IndexOf('/');
		var first = slash < 0 ? target : target[..slash];
		if (!first.EndsWith("[0]", StringComparison.Ordinal)) return null;

		var baseName = first[..^3];
		var roots = tree.Nodes.Where(node => node.Parent == 0).OrderBy(node => node.ChildIndex).ToList();
		if (roots.Any(root => TapTree.LocalType(root.Type) == baseName)) return null;

		var derived = roots.Where(root => TapHandles.Resolve(root.Handle) is { } live && DerivesFrom(live.GetType(), baseName)).ToList();
		if (derived.Count != 1) return null;

		var rest = slash < 0 ? string.Empty : target[slash..];
		return $"{TapTree.LocalType(derived[0].Type)}[0]{rest}";
	}

	// A markup path walked through the logical tree, counting as the diff counts: Type[i] is the i-th logical child
	// whose local type name is Type. From a root element where one is given, whose own name scope answers #name: the
	// names in it are the names its markup declared, so one another window or a template also uses is no question.
	// With no root the first segment counts among the snapshot's roots and #name is the snapshot's. Elements this
	// batch attached are not counted, for the reason the snapshot is not re-read after an add: the old markup the
	// removals were addressed in never had them. Null where any step misses.
	private object? ResolveLogically(object? root, string path)
	{
		var current = root;
		var isFirst = root is null;

		foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			if (segment[0] == '#')
			{
				current = root is not null ? Named(root, segment[1..])
					: tree.Resolve(segment, out var named).Length > 0 ? null : TapHandles.Resolve(named);
				isFirst = false;
				if (current is null) return null;

				continue;
			}

			var open = segment.IndexOf('[');
			if (open <= 0 || !segment.EndsWith(']')) return null;
			if (!int.TryParse(segment[(open + 1)..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var wanted)) return null;

			var type = segment[..open];
			var siblings = isFirst
				? tree.Nodes.Where(node => node.Parent == 0).OrderBy(node => node.ChildIndex).Select(node => TapHandles.Resolve(node.Handle))
				: current is DependencyObject parent ? MarkupChildren(parent) : [];
			isFirst = false;

			current = siblings
				.OfType<DependencyObject>()
				.Where(sibling => !_attached.Contains(sibling) && TapTree.LocalType(sibling.GetType().Name) == type)
				.Skip(wanted)
				.FirstOrDefault();

			if (current is null) return null;
		}

		return current;
	}

	private static object? Named(object root, string name) => root switch
	{
		FrameworkElement element => element.FindName(name),
		FrameworkContentElement content => content.FindName(name),
		_ => null,
	};

	// The logical children that are children in markup. A headered control lists its header first, and markup writes
	// that as a property, <GroupBox.Header>, which the diff does not count.
	private static IEnumerable<object?> MarkupChildren(DependencyObject parent)
	{
		var header = parent switch
		{
			HeaderedContentControl content => content.Header,
			HeaderedItemsControl items => items.Header,
			_ => null,
		};

		return LogicalTreeHelper.GetChildren(parent).Cast<object?>().Where(child => header is null || !ReferenceEquals(child, header));
	}

	private static bool DerivesFrom(Type type, string baseName)
	{
		for (var current = type.BaseType; current is not null; current = current.BaseType)
		{
			if (current.Name == baseName) return true;
		}

		return false;
	}

	// {x:Null}, {StaticResource key}, {DynamicResource key} and a plain {Binding path} are applied; any other extension
	// is refused by name, because handing "{TemplateBinding X}" to a converter would fail with a message about the text
	// rather than the extension. "{}" escapes a literal brace, as XAML reads it.
	private string SetFromExtension(string target, DependencyObject element, DependencyProperty property, (string Name, string Argument) extension)
	{
		switch (extension.Name)
		{
			case "x:Null":
			case "Null":
				if (property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null)
				{
					return $"cannot convert '{{x:Null}}' to {property.PropertyType.Name}: it is a value type";
				}

				SetLocal(element, property, null);
				return Applied;

			case "Binding":
				return SetBinding(element, property, extension.Argument);

			case "StaticResource":
			case "DynamicResource":
				var written = $"{{{extension.Name} {extension.Argument}}}";
				if (ResourceKey(extension.Argument) is not { } key) return $"cannot resolve {written}: its key names nothing in the app";

				// Checked for DynamicResource as well, which WPF accepts for a key that is nowhere: the property then
				// quietly holds nothing, and a mistyped key would be reported as applied.
				var found = Resource(target, element, key);
				if (found is null) return $"cannot resolve {written}: no resource of that key is in reach of the element";
				if (!property.PropertyType.IsInstanceOfType(found))
				{
					return $"cannot convert '{written}' to {property.PropertyType.Name}: the resource is a {found.GetType().Name}";
				}

				if (extension.Name == "StaticResource")
				{
					SetLocal(element, property, found);
					return Applied;
				}

				ReleaseBinding(element, property);
				switch (element)
				{
					case FrameworkElement framework:
						framework.SetResourceReference(property, key);
						return Applied;
					case FrameworkContentElement content:
						content.SetResourceReference(property, key);
						return Applied;
					default:
						return $"cannot set {written}: a {element.GetType().Name} cannot hold a resource reference";
				}

			default:
				return $"cannot set {{{extension.Name}}}: a live edit applies {{Binding}}, {{StaticResource}}, {{DynamicResource}} and {{x:Null}}, and no other markup extension";
		}
	}

	// The bindings a literal took the place of, so markup changed back gets the app's own binding again.
	private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, BindingBase>> Released = [];

	// Sets a local value, first letting go of a binding on the property. SetValue on a property with a two-way binding
	// does not replace the binding: WPF hands the value to it, and it writes the value into the app's own data, which
	// the app may then save. The binding goes back if the property refuses the value.
	private static void SetLocal(DependencyObject element, DependencyProperty property, object? value)
	{
		var released = ReleaseBinding(element, property);
		try
		{
			element.SetValue(property, value);
		}
		catch when (released is not null)
		{
			BindingOperations.SetBinding(element, property, released);
			throw;
		}
	}

	private static BindingBase? ReleaseBinding(DependencyObject element, DependencyProperty property)
	{
		if (BindingOperations.GetBindingBase(element, property) is not { } binding) return null;

		Released.GetOrCreateValue(element)[property] = binding;
		BindingOperations.ClearBinding(element, property);
		return binding;
	}

	// A binding made only of the parts read here is built from the markup. One with any other part -- a converter, a
	// relative source -- cannot be, but where it is the binding a live edit took off this property, that one goes back.
	private static string SetBinding(DependencyObject element, DependencyProperty property, string argument)
	{
		var path = string.Empty;
		string? unread = argument.Contains('{') ? "a nested markup extension" : null;
		var binding = new Binding();
		foreach (var part in argument.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
		{
			var equals = part.IndexOf('=');
			var name = equals < 0 ? "Path" : part[..equals].Trim();
			var value = equals < 0 ? part : part[(equals + 1)..].Trim();
			switch (name)
			{
				case "Path":
					path = value;
					break;
				case "ElementName":
					binding.ElementName = value;
					break;
				case "Mode" when Enum.TryParse<BindingMode>(value, out var mode):
					binding.Mode = mode;
					break;
				case "UpdateSourceTrigger" when Enum.TryParse<UpdateSourceTrigger>(value, out var trigger):
					binding.UpdateSourceTrigger = trigger;
					break;
				default:
					unread ??= name;
					break;
			}
		}

		if (unread is null)
		{
			if (path.Length > 0) binding.Path = new PropertyPath(path);
			BindingOperations.SetBinding(element, property, binding);
			return Applied;
		}

		var isTheReleasedOne = Released.TryGetValue(element, out var kept) && kept.TryGetValue(property, out var was)
			&& was is Binding { Path: { } wasPath } && wasPath.Path == path;
		if (!isTheReleasedOne) return $"cannot set {{Binding}}: a live edit reads Path, ElementName, Mode and UpdateSourceTrigger, and this one has {unread}";

		BindingOperations.SetBinding(element, property, kept![property]);
		return Applied;
	}

	// A resource key as markup writes it: text, or {x:Static Type.Member} and {x:Type Name}, which name an object. Null
	// where one of those names nothing.
	private object? ResourceKey(string argument)
	{
		if (!argument.StartsWith('{')) return argument;
		if (MarkupExtension(argument) is not { } inner) return null;

		var name = inner.Argument[(inner.Argument.IndexOf(':') + 1)..];
		if (inner.Name == "x:Type") return TapTypes.Find(name, tree.QualifiedTypesNamed(name));
		if (inner.Name != "x:Static") return null;

		var dot = name.LastIndexOf('.');
		if (dot <= 0 || TapTypes.Find(name[..dot], tree.QualifiedTypesNamed(name[..dot])) is not { } type) return null;

		const BindingFlags Static = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;
		return type.GetProperty(name[(dot + 1)..], Static)?.GetValue(null) ?? type.GetField(name[(dot + 1)..], Static)?.GetValue(null);
	}

	// A resource as the element will see it. One this batch is still building is in no tree, so its own search ends at
	// itself and the app, and a style its window declares would be missed: the search goes on from where the batch is
	// about to put it.
	private object? Resource(string target, DependencyObject element, object key)
	{
		object? from = element;
		var at = target;
		while (true)
		{
			var found = from switch
			{
				FrameworkElement framework => framework.TryFindResource(key),
				FrameworkContentElement content => content.TryFindResource(key),
				_ => Application.Current?.TryFindResource(key),
			};
			if (found is not null || !TapTree.IsSlot(at)) return found;

			var home = _commands.FirstOrDefault(command => command.Arg == at);
			if (home is null || Resolve(home.Target, out _, out from).Length > 0) return null;

			at = home.Target;
		}
	}

	private static string NoProperty(DependencyObject element, string name) =>
		element.GetType().GetEvent(name) is null
			? "property not found"
			: $"property not found: {name} is an event, and a live edit cannot connect a handler";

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

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Windows;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// Turning the names an apply carries into WPF's types, dependency properties and values: a local type name
/// such as <c>Border</c> into the type it means, <c>Grid.Row</c> into the attached property behind it, and a
/// value's text into the object markup would have made of it.
/// <para>
/// Markup names a type by a local name and an XML prefix whose namespace nothing on this side can see, so a name
/// is tried as given, then as the full names the live tree reports for elements of that local name -- the app's
/// own answer about its own types -- then in the namespaces a XAML author writing WPF would have meant, then in
/// every assembly the app has loaded. Answers are cached by name, since the same few names come in every batch.
/// </para>
/// <para>
/// The value-type hint an apply carries is spelled in UWP's names, because RoseMCP's markup diff infers it once
/// for every framework: <c>Windows.UI.Xaml.Media.SolidColorBrush</c>, <c>Windows.Foundation.Double</c>. It is
/// read as a hint and mapped to WPF's spelling; one that does not resolve, or names a type the property cannot
/// hold, is dropped, and the property's own type decides, as the native taps fall back to the declared type.
/// </para>
/// </summary>
internal static class TapTypes
{
	/// <summary>The WPF namespaces a bare type name is looked for in, after the live tree, in the order markup authors mean them.</summary>
	private static readonly string[] Namespaces =
	[
		"System.Windows.Controls.",
		"System.Windows.Controls.Primitives.",
		"System.Windows.Documents.",
		"System.Windows.Shapes.",
		"System.Windows.Media.",
		"System.Windows.",
	];

	/// <summary>WPF's own assemblies, searched before the app's: PresentationFramework, PresentationCore, WindowsBase.</summary>
	private static readonly Assembly[] Framework =
	[
		typeof(FrameworkElement).Assembly,
		typeof(UIElement).Assembly,
		typeof(DependencyObject).Assembly,
	];

	private static readonly ConcurrentDictionary<string, Type> ByName = new(StringComparer.Ordinal);

	/// <summary>
	/// The type a markup name means: <paramref name="name"/> as given, then each of <paramref name="qualified"/>
	/// (the full names the live tree reports for that local name), then the WPF namespaces, then any loaded
	/// assembly's public type of that local name. Null where nothing answers.
	/// </summary>
	public static Type? Find(string name, IEnumerable<string> qualified)
	{
		if (name.Length == 0) return null;

		foreach (var candidate in Candidates(name, qualified))
		{
			if (Named(candidate) is { } type) return type;
		}

		return name.Contains('.') ? null : ByLocalName(name);
	}

	/// <summary>
	/// The dependency property <paramref name="name"/> names on <paramref name="element"/>: a plain name is looked
	/// up on the element's type and its bases, and a dotted <c>Owner.Name</c> is the attached property
	/// <c>NameProperty</c> declared on the owner type, which is found as <see cref="Find"/> finds a type.
	/// </summary>
	public static DependencyProperty? Property(DependencyObject element, string name, IEnumerable<string> qualified)
	{
		var dot = name.LastIndexOf('.');
		if (dot < 0) return Declared(element.GetType(), name);

		var ownerName = name[..dot];
		var propertyName = name[(dot + 1)..];
		if (ownerName.Length == 0 || propertyName.Length == 0) return null;

		// An owner that is the element's own type, or one of its bases, is checked first: Border.Background
		// written in full on a Border means the Background the Border has.
		for (var type = element.GetType(); type is not null; type = type.BaseType)
		{
			if (type.Name == ownerName) return Declared(type, propertyName);
		}

		return Find(ownerName, qualified) is { } owner ? Declared(owner, propertyName) : null;
	}

	/// <summary>
	/// <paramref name="text"/> as a value <paramref name="property"/> on <paramref name="element"/> can hold. Tries
	/// the hint first, because it carries intent the runtime does not have, then the property's own converter --
	/// the one on its CLR property, which is the one XAML itself uses (<c>Width</c>'s <c>LengthConverter</c>, which
	/// reads <c>Auto</c>) -- then the converter of the property's type. A string-valued or object-valued property
	/// takes the text as it is. Throws, with the last converter's reason, where nothing converts it.
	/// </summary>
	public static object? Convert(DependencyObject element, DependencyProperty property, string hint, string text, out Type convertedAs)
	{
		var propertyType = property.PropertyType;
		convertedAs = propertyType;

		if (propertyType == typeof(string) || propertyType == typeof(object)) return text;

		Exception? failure = null;
		foreach (var (type, converter) in Converters(element, property, hint))
		{
			try
			{
				if (!converter.CanConvertFrom(typeof(string))) continue;

				var value = converter.ConvertFromInvariantString(text);
				if (value is not null && !propertyType.IsInstanceOfType(value)) continue;

				convertedAs = type;
				return value;
			}
			catch (Exception exception) when (exception is FormatException or NotSupportedException or ArgumentException or InvalidOperationException)
			{
				failure = exception.InnerException ?? exception;
			}
		}

		throw new FormatException(failure?.Message ?? $"no converter reads text as {propertyType.Name}", failure);
	}

	/// <summary>
	/// The hint's spelling in WPF: <c>Windows.UI.Xaml.X</c> and <c>Microsoft.UI.Xaml.X</c> are
	/// <c>System.Windows.X</c>, and <c>Windows.Foundation.Double</c>, <c>Boolean</c> and <c>String</c> are
	/// <c>System</c>'s. Anything else is left as it is.
	/// </summary>
	public static string MapHint(string hint)
	{
		foreach (var root in new[] { "Windows.UI.Xaml.", "Microsoft.UI.Xaml." })
		{
			if (hint.StartsWith(root, StringComparison.Ordinal)) return "System.Windows." + hint[root.Length..];
		}

		const string Foundation = "Windows.Foundation.";
		if (hint.StartsWith(Foundation, StringComparison.Ordinal)) return "System." + hint[Foundation.Length..];

		return hint;
	}

	private static IEnumerable<(Type Type, TypeConverter Converter)> Converters(DependencyObject element, DependencyProperty property, string hint)
	{
		var hinted = hint.Length == 0 ? null : Named(MapHint(hint));
		var usable = hinted is not null && property.PropertyType.IsAssignableFrom(hinted);
		if (usable) yield return (hinted!, TypeDescriptor.GetConverter(hinted!));

		var descriptor = DependencyPropertyDescriptor.FromProperty(property, element.GetType());
		if (descriptor?.Converter is { } own) yield return (property.PropertyType, own);

		yield return (property.PropertyType, TypeDescriptor.GetConverter(property.PropertyType));
	}

	private static IEnumerable<string> Candidates(string name, IEnumerable<string> qualified)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal) { name };
		yield return name;

		foreach (var full in qualified)
		{
			if (seen.Add(full)) yield return full;
		}

		if (name.Contains('.')) yield break;

		foreach (var space in Namespaces)
		{
			if (seen.Add(space + name)) yield return space + name;
		}
	}

	// Only a type that was found is kept: the assembly holding one that was not may load a moment later.
	private static Type? Cached(string key, Func<string, Type?> find)
	{
		if (ByName.TryGetValue(key, out var known)) return known;
		if (find(key) is not { } found) return null;

		return ByName.GetOrAdd(key, found);
	}

	// A type by its full name: WPF's assemblies first, then every assembly the app has loaded.
	private static Type? Named(string fullName) => Cached(fullName, static full =>
	{
		foreach (var assembly in Framework)
		{
			if (assembly.GetType(full, throwOnError: false) is { } type) return type;
		}

		if (Type.GetType(full, throwOnError: false) is { } system) return system;

		foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
		{
			if (assembly.IsDynamic) continue;

			try
			{
				if (assembly.GetType(full, throwOnError: false) is { } type) return type;
			}
			catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or BadImageFormatException)
			{
				// An assembly that cannot answer for its own types names none of them.
			}
		}

		return null;
	});

	// A public type of this local name in any assembly the app loaded, its own first: the app's controls are what
	// a name WPF does not know is most likely to mean.
	private static Type? ByLocalName(string local) => Cached("*" + local, static key =>
	{
		var wanted = key[1..];
		var assemblies = AppDomain.CurrentDomain.GetAssemblies()
			.Where(assembly => !assembly.IsDynamic)
			.OrderBy(assembly => Framework.Contains(assembly) || IsPlatform(assembly) ? 1 : 0);

		foreach (var assembly in assemblies)
		{
			Type[] types;
			try
			{
				types = assembly.GetExportedTypes();
			}
			catch (Exception exception) when (exception is NotSupportedException or FileNotFoundException or FileLoadException or ReflectionTypeLoadException)
			{
				continue;
			}

			if (types.FirstOrDefault(type => type.Name == wanted) is { } found) return found;
		}

		return null;
	});

	private static bool IsPlatform(Assembly assembly)
	{
		var name = assembly.GetName().Name ?? string.Empty;
		return name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal) || name == "mscorlib";
	}

	// A dependency property declared on a type or inherited by it: DependencyProperty.FromName walks the bases,
	// and the public static field is the fallback for an attached property registered with an owner whose
	// static constructor has not run yet, which FromName cannot see.
	private static DependencyProperty? Declared(Type type, string name)
	{
		if (DependencyPropertyDescriptor.FromName(name, type, type) is { } descriptor) return descriptor.DependencyProperty;

		var field = type.GetField(name + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
		return field?.GetValue(null) as DependencyProperty;
	}
}

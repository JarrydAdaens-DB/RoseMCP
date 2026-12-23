using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// Whether an element was declared in the app's own markup, which is what Just my XAML prefers over a control
/// template's parts, and whether a type is the framework's own, which every candidate row says.
/// <para>
/// The in-box taps decide the first from the element's source URI alone. WPF records a source position only
/// for markup loaded while its source-info switch was on, which an app Rose attached to never had, so the
/// position decides where there is one and a structural rule decides where there is not: an element that is
/// not a template part, not a container an items control generated, and whose nearest enclosing name scope --
/// the window, page or user control whose markup declared it -- is a type of the app's own.
/// </para>
/// </summary>
internal static class AppMarkup
{
	private static readonly string[] FrameworkAssemblies = ["PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml"];

	/// <summary>
	/// Whether <paramref name="element"/> came out of the app's own markup rather than a template, a generator
	/// or a library. False where nothing says so, as a missing source is not claimed on the in-box taps either.
	/// </summary>
	public static bool IsAppXaml(DependencyObject element)
	{
		var (file, _, _) = TapSource.Of(element);
		if (file.Length > 0) return IsAppSource(file);

		if (element is FrameworkElement { TemplatedParent: not null }) return false;
		if (IsGeneratedContainer(element)) return false;

		for (var node = element; node is not null; node = ParentOf(node))
		{
			if (NameScope.GetNameScope(node) is not null) return IsAppAssembly(node.GetType().Assembly);
		}

		return false;
	}

	/// <summary>
	/// Whether <paramref name="type"/> is WPF's own, by the assembly it comes from: a namespace test would call
	/// an app's own <c>System.Windows.*</c> type the framework's.
	/// </summary>
	public static bool IsFrameworkType(Type type)
	{
		var name = type.Assembly.GetName().Name ?? string.Empty;
		return FrameworkAssemblies.Contains(name, StringComparer.Ordinal)
			|| name.StartsWith("PresentationFramework.", StringComparison.Ordinal);
	}

	// A file on disk is the app's own; a pack URI is when the component it names is the app's own assembly.
	private static bool IsAppSource(string file)
	{
		const string Component = ";component/";
		var at = file.IndexOf(Component, StringComparison.OrdinalIgnoreCase);
		if (!file.StartsWith("pack:", StringComparison.OrdinalIgnoreCase) || at < 0) return true;

		var start = file.LastIndexOf('/', at) + 1;
		// A pack URI may give the version and key too: /Concourse;V1.5.76.0;component/...
		var assembly = file[start..at].Split(';')[0];
		return string.Equals(assembly, Assembly.GetEntryAssembly()?.GetName().Name, StringComparison.OrdinalIgnoreCase);
	}

	// The entry assembly, or one deployed beside it that is not WPF: a library from a package lives beside the
	// app too, but its user controls are declared in its own markup, so it is the type of the scope that is
	// asked about, never the element's.
	private static bool IsAppAssembly(Assembly assembly)
	{
		if (assembly == Assembly.GetEntryAssembly()) return true;
		if (FrameworkAssemblies.Contains(assembly.GetName().Name ?? string.Empty, StringComparer.Ordinal)) return false;
		if (assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location)) return false;

		var folder = Path.GetDirectoryName(assembly.Location);
		var appFolder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
		return string.Equals(folder, appFolder, StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsGeneratedContainer(DependencyObject element)
	{
		var owner = ItemsControl.ItemsControlFromItemContainer(element);
		if (owner is null) return false;

		var item = owner.ItemContainerGenerator.ItemFromContainer(element);
		return !ReferenceEquals(item, element);
	}

	// Up the logical tree where there is one, which leads out of a popup to the element that owns it; up the
	// visual tree where there is not.
	private static DependencyObject? ParentOf(DependencyObject node) =>
		LogicalTreeHelper.GetParent(node) ?? (node is Visual ? VisualTreeHelper.GetParent(node) : null);
}

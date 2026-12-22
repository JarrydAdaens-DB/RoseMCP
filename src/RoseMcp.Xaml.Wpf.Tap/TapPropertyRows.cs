using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;

using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// One element's properties as a <c>properties</c> reply carries them: an <see cref="TapRows.Element"/> row,
/// then a <see cref="TapRows.Property"/> row for each dependency property, with its value, where that value came
/// from, and whether it can be changed live.
/// <para>
/// The properties are everything set on the element -- its local values, attached properties included -- and
/// every dependency property its type and the attached-property providers offer it. Without defaults, a
/// property whose value is the framework's default is left out, because the default view is evidence of what
/// the markup, a style or the app set; with them, everything is there. At most <see cref="MaximumRows"/>, as the
/// native taps cap theirs, and where that cuts, defaults go before anything that was set.
/// </para>
/// <para>
/// Reading has no side effect here. A second read of the same element answers exactly what the first did,
/// because <see cref="DependencyObject.GetValue"/> creates nothing, which the native taps cannot say.
/// </para>
/// <para>
/// Runs on the element's own dispatcher; the caller gets it there.
/// </para>
/// </summary>
internal static class TapPropertyRows
{
	/// <summary>The most property rows one reply carries.</summary>
	public const int MaximumRows = 256;

	private static readonly Attribute[] EveryProperty = [new PropertyFilterAttribute(PropertyFilterOptions.All)];

	/// <summary>The whole reply for <paramref name="element"/>: <c>ok</c>, the element row, then the property rows.</summary>
	public static string Reply(DependencyObject element, bool includeDefaults, out int written)
	{
		var (file, line, column) = TapSource.Of(element);

		var reply = new StringBuilder();
		reply.Append(TapRows.PropertiesOk).Append('\n');
		reply.Append(TapRows.Element(TapVisualTree.TypeNameOf(element), file, line, column)).Append('\n');

		var rows = Rows(element, includeDefaults);
		foreach (var row in rows) reply.Append(row).Append('\n');

		written = rows.Count;
		return reply.ToString();
	}

	private static List<string> Rows(DependencyObject element, bool includeDefaults)
	{
		var candidates = new List<(string Name, bool IsDefault, string Row)>();
		foreach (var property in PropertiesOf(element))
		{
			var source = DependencyPropertyHelper.GetValueSource(element, property);
			var isDefault = source.BaseValueSource == BaseValueSource.Default && !source.IsAnimated;
			if (isDefault && !includeDefaults) continue;

			var name = NameOf(element, property);
			candidates.Add((name, isDefault, Row(element, property, name, source)));
		}

		// Ordered by name, so two reads compare line for line. Where the cap cuts, what was set outlives what
		// was not, because a reply that drops a local value to keep a default answers the wrong question.
		var kept = candidates.Count <= MaximumRows
			? candidates
			: [.. candidates.OrderBy(candidate => candidate.IsDefault).ThenBy(candidate => candidate.Name, StringComparer.Ordinal).Take(MaximumRows)];

		return [.. kept.OrderBy(candidate => candidate.Name, StringComparer.Ordinal).Select(candidate => candidate.Row)];
	}

	// Every dependency property worth reporting: what is set locally, which is the only place an attached
	// property set on the element is certain to be listed, and every property the type descriptor offers it,
	// attached ones from their providers included. Counted once each.
	private static IEnumerable<DependencyProperty> PropertiesOf(DependencyObject element)
	{
		var seen = new HashSet<DependencyProperty>();

		var local = element.GetLocalValueEnumerator();
		while (local.MoveNext())
		{
			if (seen.Add(local.Current.Property)) yield return local.Current.Property;
		}

		foreach (PropertyDescriptor descriptor in TypeDescriptor.GetProperties(element, EveryProperty))
		{
			var property = DependencyPropertyDescriptor.FromProperty(descriptor)?.DependencyProperty;
			if (property is not null && seen.Add(property)) yield return property;
		}
	}

	private static string Row(DependencyObject element, DependencyProperty property, string name, ValueSource source)
	{
		object? value;
		string? text;
		bool unavailable;
		try
		{
			value = element.GetValue(property);
			text = TapValueText.Render(value, out unavailable);
		}
		catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException)
		{
			value = null;
			text = string.Empty;
			unavailable = true;
		}

		var (file, line, column) = WhereSet(element, source);
		var writable = property.ReadOnly
			? $"read-only: {property.OwnerType.Name}.{property.Name} is a read-only dependency property"
			: TapRows.Writable;

		return TapRows.Property(
			name,
			text,
			value?.GetType().FullName ?? property.PropertyType.FullName ?? property.PropertyType.Name,
			property.OwnerType.FullName ?? property.OwnerType.Name,
			Provenance(source),
			file,
			line,
			column,
			unavailable,
			writable);
	}

	/// <summary>
	/// Where a value came from, in the names the native taps use. WPF's own source names are those names,
	/// except that its theme style is <c>DefaultStyle</c> where the native taps say <c>BuiltInStyle</c>, and
	/// it has no visual-state source: a visual state's storyboard reads as <c>Animation</c>.
	/// </summary>
	public static string Provenance(ValueSource source)
	{
		if (source.IsAnimated) return "Animation";
		if (source.IsCoerced) return "Coercion";

		return source.BaseValueSource.ToString();
	}

	/// <summary>
	/// A property's name as markup writes it: its own name for a property of the element's type, and
	/// <c>Owner.Name</c> for an attached one, so <c>Grid.Row</c> reads back by the name it was set by.
	/// </summary>
	public static string NameOf(DependencyObject element, DependencyProperty property)
	{
		var descriptor = DependencyPropertyDescriptor.FromProperty(property, element.GetType());
		var isAttached = descriptor is null || descriptor.IsAttached;

		return isAttached ? $"{property.OwnerType.Name}.{property.Name}" : property.Name;
	}

	// Where the thing that set the value was declared, where that is something other than the element: the
	// style for a style's value, the template for a template's. A value the element set itself has no
	// position of its own to report -- the element's row carries the element's -- and claiming the element's
	// for every one of its properties would make a real attribution indistinguishable from a made-up one.
	// Known only where the app was loaded with source info.
	private static (string File, int Line, int Column) WhereSet(DependencyObject element, ValueSource source)
	{
		object? setter = source.BaseValueSource switch
		{
			BaseValueSource.Style or BaseValueSource.StyleTrigger or BaseValueSource.ImplicitStyleReference => StyleOf(element),
			BaseValueSource.TemplateTrigger => (element as Control)?.Template,
			BaseValueSource.ParentTemplate or BaseValueSource.ParentTemplateTrigger => TemplateOf(element),
			_ => null,
		};

		return TapSource.Of(setter);
	}

	private static Style? StyleOf(DependencyObject element) => element switch
	{
		FrameworkElement framework => framework.Style,
		FrameworkContentElement content => content.Style,
		_ => null,
	};

	private static FrameworkTemplate? TemplateOf(DependencyObject element)
	{
		var templatedParent = element switch
		{
			FrameworkElement framework => framework.TemplatedParent,
			FrameworkContentElement content => content.TemplatedParent,
			_ => null,
		};

		return templatedParent switch
		{
			Control control => control.Template,
			ContentPresenter presenter => presenter.ContentTemplate,
			_ => null,
		};
	}
}

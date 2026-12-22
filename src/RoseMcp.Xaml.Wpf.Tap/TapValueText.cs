using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// One value as a property read shows it, and as an edit records what a property said before it. One renderer
/// for both, because the two are compared by the person reading them: an edit whose "was" says a handle where
/// the property list said a colour reads as two different properties.
/// <para>
/// The text is markup's own form wherever the value has one, so a value read here can be written back: a
/// <see cref="SolidColorBrush"/> is its colour, <c>#AARRGGBB</c>, as the native taps resolve one; a
/// <c>Thickness</c> is <c>24,24,24,24</c> and a <c>CornerRadius</c> <c>8,8,8,8</c>, the forms their converters
/// write. An object with no text form -- a style, a template, a gradient brush -- is its handle, as the native
/// taps hand one back, so <c>properties</c> on that handle reads it in turn.
/// </para>
/// </summary>
internal static class TapValueText
{
	/// <summary>
	/// <paramref name="value"/> as text: null for a null value, otherwise never null. <paramref name="unavailable"/>
	/// is set where nothing could be made of a value that is there, so an empty answer that is a gap is never
	/// mistaken for a property that is unset.
	/// </summary>
	public static string? Render(object? value, out bool unavailable)
	{
		unavailable = false;
		switch (value)
		{
			case null:
				return null;
			case string text:
				return text;
			case SolidColorBrush brush:
				return brush.Color.ToString(CultureInfo.InvariantCulture);
		}

		var type = value.GetType();
		var converted = Converted(value, type);
		if (converted is not null) return converted;

		// Anything of the framework's own -- an element, a style, a template, a frozen brush -- is reachable by
		// handle, which is what the native taps answer for an object the framework will not put into words.
		if (value is DispatcherObject) return Handle(value);

		var plain = value.ToString();
		var saysSomething = !string.IsNullOrEmpty(plain) && plain != type.FullName && plain != type.Name;
		if (saysSomething) return plain;

		if (!type.IsValueType) return Handle(value);

		unavailable = true;
		return string.Empty;
	}

	// The converter's invariant text, where the type has a converter of its own that writes one. The base
	// TypeConverter writes ToString, and the collection and reference converters write placeholders such as
	// "(Collection)", none of which is the value.
	private static string? Converted(object value, Type type)
	{
		TypeConverter converter;
		try
		{
			converter = TypeDescriptor.GetConverter(type);
		}
		catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or ArgumentException)
		{
			return null;
		}

		var writesItsOwnText = converter.GetType() != typeof(TypeConverter)
			&& converter is not (ReferenceConverter or CollectionConverter)
			&& converter.CanConvertTo(typeof(string));
		if (!writesItsOwnText) return null;

		try
		{
			var text = converter.ConvertToInvariantString(value);
			var isTheValue = !string.IsNullOrEmpty(text) && text != type.FullName && text != type.Name;
			return isTheValue ? text : null;
		}
		catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
		{
			// A converter that writes some values of its type and not others -- a transform other than a matrix.
			return null;
		}
	}

	private static string Handle(object value) => TapHandles.For(value).ToString(CultureInfo.InvariantCulture);
}

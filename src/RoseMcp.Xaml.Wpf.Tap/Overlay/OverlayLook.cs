using System.Windows.Media;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The toolbar's colours and sizes, stated once and matching the in-box tap's number for number
/// (<c>tap_widgets.h</c>, <c>tap_overlay.h</c>). All sizes are DIPs, which WPF and XAML share, so nothing is
/// converted.
/// <para>
/// The toolbar is always dark: every colour is a constant and no theme resource is read, because it sits on
/// top of somebody else's app and has to look the same over every one of them. The chip tooltip is the one
/// exception, being the framework's default tooltip.
/// </para>
/// </summary>
internal static class OverlayLook
{
	/// <summary>A chip's width and height.</summary>
	public const double ChipSize = 24.0;

	/// <summary>How much white a chip takes under the pointer.</summary>
	public const double HoverWash = 0.14;

	/// <summary>How much white a chip takes while pressed.</summary>
	public const double PressWash = 0.26;

	/// <summary>The whole chip's opacity while it cannot be clicked: fill, wash and content together.</summary>
	public const double DisabledFade = 0.5;

	/// <summary>The panel's opacity while the person is using it, or a mode is on.</summary>
	public const double PanelNear = 1.0;

	/// <summary>The panel's opacity the rest of the time, so a toolbar that outlives every session stays out of the way.</summary>
	public const double PanelFar = 0.5;

	/// <summary>How far the toolbar's home sits from the top edge of the app.</summary>
	public const double EdgeMargin = 16.0;

	/// <summary>How long the panel takes to fade between near and far.</summary>
	public static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(160);

	/// <summary>The icon font every glyph is drawn in.</summary>
	public static readonly FontFamily IconFont = new("Segoe MDL2 Assets");

	/// <summary>The font everything else is drawn in, stated rather than inherited from an app that may have changed it.</summary>
	public static readonly FontFamily TextFont = new("Segoe UI");

	/// <summary>RoseMCP's own accent, the crimson of the app icon's tile: a lit chip.</summary>
	public static readonly SolidColorBrush Accent = Brush(0xFF, 0xC2, 0x18, 0x5B);

	/// <summary>A chip at rest.</summary>
	public static readonly SolidColorBrush Idle = Brush(0xFF, 0x2C, 0x2C, 0x36);

	/// <summary>The panel's background.</summary>
	public static readonly SolidColorBrush PanelBackground = Brush(0xF0, 0x1C, 0x1C, 0x22);

	/// <summary>The panel's edge.</summary>
	public static readonly SolidColorBrush PanelBorder = Brush(0xFF, 0x53, 0x53, 0x63);

	/// <summary>Glyphs and drawn icons.</summary>
	public static readonly SolidColorBrush Ink = Brush(0xFF, 0xDC, 0xDC, 0xDC);

	/// <summary>The rose mark.</summary>
	public static readonly SolidColorBrush Mark = Brush(0xFF, 0xE4, 0xE4, 0xEC);

	/// <summary>The hover and press wash, whose strength is the element's opacity.</summary>
	public static readonly SolidColorBrush Wash = Brush(0xFF, 0xFF, 0xFF, 0xFF);

	/// <summary>Anything that must take the pointer without being seen: the grip, the thumb.</summary>
	public static readonly SolidColorBrush Clear = Brush(0x00, 0x00, 0x00, 0x00);

	/// <summary>The faint blue over the app while a pointer mode is armed, which says a mode is on: a transparent layer would read as a hung app.</summary>
	public static readonly SolidColorBrush ArmedWash = Brush(0x14, 0x00, 0x78, 0xD4);

	/// <summary>A frozen solid brush, so it can be shared between elements and threads.</summary>
	public static SolidColorBrush Brush(byte a, byte r, byte g, byte b)
	{
		var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
		brush.Freeze();
		return brush;
	}

	/// <summary>A frozen grey, as the native <c>Label</c> takes one byte for all three channels.</summary>
	public static SolidColorBrush Grey(byte grey) => Brush(0xFF, grey, grey, grey);
}

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The chips a tool can take over, in the order the toolbar shows them, left to right. Hide is not here: it is
/// the toolbar's own and always works.
/// </summary>
internal enum ToolbarChipKind
{
	Select,
	Delay,
	Rulers,
	JustMyXaml,
	Deselect,
	Magnify,
	Changes,
	Ask,
}

/// <summary>Every word the toolbar shows on its own chips, exactly as the in-box tap shows them.</summary>
internal static class ToolbarWords
{
	/// <summary>What a chip says after its tooltip while no tool on WPF has taken it over.</summary>
	public const string NotOnWpf = " -- not on WPF yet";

	/// <summary>The Hide chip's tooltip.</summary>
	public const string Hide = "Hide";

	/// <summary>The window title of the toolbar, which is also what UI Automation calls it.</summary>
	public const string ToolbarTitle = "RoseMCP toolbar";

	/// <summary>The window title of the click-through layer over the app.</summary>
	public const string MarksTitle = "RoseMCP marks";

	/// <summary>The tooltip of each chip a tool takes over. Each <c>--</c> is two ASCII hyphens, as the native strings are.</summary>
	public static string Tip(ToolbarChipKind chip) => chip switch
	{
		ToolbarChipKind.Select => "Select element, after the delay if one is set -- click again to stop",
		ToolbarChipKind.Delay => "Delay before select -- with a delay set, Select element counts down first, then enters select mode. Open the flyout or hover the control meanwhile",
		ToolbarChipKind.Rulers => "Rulers -- show the picked element's margin and padding, and measure from it to whatever the pointer is over. Click an element to pin the measurement to it, click it again to anchor there instead. Click Rulers again to stop",
		ToolbarChipKind.JustMyXaml => "Just my XAML -- pick the element declared in the app's own markup, not a control template's parts",
		ToolbarChipKind.Deselect => "Deselect -- clear the picked element and its mark",
		ToolbarChipKind.Magnify => "Magnify -- scale the app, or inspect its pixels and read the colour under the pointer",
		ToolbarChipKind.Changes => "Changes -- outline what agents' live edits changed, each tagged with its change. The tags fade after 10 minutes",
		ToolbarChipKind.Ask => "Ask an agent about this -- the pinned measurement, the lens colour, or the picked element, in the Inspector's note",
		_ => throw new ArgumentOutOfRangeException(nameof(chip), chip, null),
	};

	/// <summary>A delay as the menu and the Delay chip's automation name word it: <c>No delay</c>, <c>3-second delay</c>.</summary>
	public static string Delay(int seconds) => seconds <= 0 ? "No delay" : $"{seconds}-second delay";

	/// <summary>The Delay chip's automation name, which carries the current delay because the icon is the only other place it shows.</summary>
	public static string DelayName(int seconds) => "Delay before select: " + Delay(seconds);
}

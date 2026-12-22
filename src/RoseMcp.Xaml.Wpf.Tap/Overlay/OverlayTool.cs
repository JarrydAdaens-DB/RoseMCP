using System.Reflection;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// What a tool says about one chip it takes over: what a click does, and, where the in-box tap's rule for that
/// chip is not the one wanted, when it is lit and when it is enabled.
/// </summary>
internal sealed class ChipTool
{
	/// <summary>Runs on the overlay's UI thread when the chip is clicked.</summary>
	public required Action Clicked { get; init; }

	/// <summary>When the chip shows the accent. Null takes the native rule over <see cref="OverlayState"/>, given on <see cref="ChipRules.Lit"/>.</summary>
	public Func<bool>? IsLit { get; init; }

	/// <summary>When the chip can be clicked. Null takes the native rule over <see cref="OverlayState"/>, given on <see cref="ChipRules.Enabled"/>.</summary>
	public Func<bool>? IsEnabled { get; init; }
}

/// <summary>
/// The in-box tap's rules for which chip is lit and which is enabled (<c>Chrome()</c> in <c>tap_overlay.h</c>,
/// with the zoom and timer tools' own), over <see cref="OverlayState"/>. The defaults for every
/// <see cref="ChipTool"/> that does not say otherwise.
/// </summary>
internal static class ChipRules
{
	/// <summary>Whether <paramref name="chip"/> shows the accent in <paramref name="state"/>.</summary>
	public static bool Lit(ToolbarChipKind chip, OverlayState state) => chip switch
	{
		ToolbarChipKind.Select => state.Mode == PointerMode.Select,
		ToolbarChipKind.Rulers => state.Mode == PointerMode.Rulers,
		ToolbarChipKind.JustMyXaml => state.JustMyXaml,
		ToolbarChipKind.Changes => state.ChangesShown,
		ToolbarChipKind.Magnify => state.Zoom != ZoomKind.Off,
		ToolbarChipKind.Ask => state.AskWaiting,

		// The delay shows on the icon and the menu marks the choice, so the chip itself is never lit; Deselect is an action.
		_ => false,
	};

	/// <summary>
	/// Whether <paramref name="chip"/> can be clicked in <paramref name="state"/>. Deselect needs a pick. Ask
	/// needs something to ask about: the native rule is the lens being on or a subject existing, and a pick is
	/// the subject this state can see, so the Ask tool supplies its own rule where it knows more.
	/// </summary>
	public static bool Enabled(ToolbarChipKind chip, OverlayState state) => chip switch
	{
		ToolbarChipKind.Deselect => state.HasPick,
		ToolbarChipKind.Ask => state.Zoom == ZoomKind.Lens || state.HasPick,
		_ => true,
	};
}

/// <summary>
/// A piece of the overlay that is not the toolbar itself: Select, Rulers, Delay, Magnify, Changes, Ask. A
/// concrete class with a parameterless constructor anywhere in this assembly is found by reflection and made
/// once, so adding a tool edits nothing shared, as adding a command does not.
/// <para>
/// <see cref="Chips"/> is read once, when the tools are made. <see cref="Attach"/> runs on the overlay's UI
/// thread each time the overlay goes up over a window, after its surfaces exist and before the toolbar is first
/// drawn; <see cref="Detach"/> runs on the same thread as they go, which is when this copy of the tap is
/// stopped or the window they covered is closed. A tool's state that belongs to the person rather than to a
/// window lives in <see cref="OverlayState"/>, which outlasts both.
/// </para>
/// </summary>
internal abstract class OverlayTool
{
	/// <summary>The chips this tool takes over. A chip no tool takes is shown disabled, saying it is not on WPF yet.</summary>
	public virtual IEnumerable<KeyValuePair<ToolbarChipKind, ChipTool>> Chips => [];

	/// <summary>The overlay is up over a window: add rows to the toolbar, marks to the marks layer, listen for the pointer.</summary>
	public virtual void Attach(TapOverlay overlay)
	{
	}

	/// <summary>The overlay is going: let go of anything held on its surfaces or its window.</summary>
	public virtual void Detach(TapOverlay overlay)
	{
	}
}

/// <summary>Every <see cref="OverlayTool"/> in this assembly, made once, in a stable order.</summary>
internal static class OverlayTools
{
	private static readonly Lazy<IReadOnlyList<OverlayTool>> Found = new(Discover);

	/// <summary>Every tool, ordered by type name so they attach the same way every time.</summary>
	public static IReadOnlyList<OverlayTool> All => Found.Value;

	private static IReadOnlyList<OverlayTool> Discover()
	{
		var tools = new List<OverlayTool>();
		foreach (var type in typeof(OverlayTool).Assembly.GetTypes().OrderBy(type => type.FullName, StringComparer.Ordinal))
		{
			var isTool = typeof(OverlayTool).IsAssignableFrom(type) && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) is not null;
			if (!isTool) continue;

			try
			{
				tools.Add((OverlayTool)Activator.CreateInstance(type)!);
			}
			catch (TargetInvocationException exception)
			{
				TapLog.Write($"The overlay tool {type.Name} could not be made, so its chips stay off: {exception.InnerException}");
			}
		}

		return tools;
	}
}

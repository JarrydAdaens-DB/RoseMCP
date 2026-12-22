using System.Globalization;
using System.Windows;

using RoseMcp.Tap.Protocol;
using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>selecthandle &lt;h&gt;</c>: picks the element a handle names, with no hit test anywhere in the path, and
/// answers <c>selected</c> or <c>none</c>. What reaches a control a click cannot, and how an agent picks by
/// type, name or file rather than asking a person to point.
/// <para>
/// <c>none</c> for zero, a handle never issued or whose object has gone, an object that is not a
/// <see cref="UIElement"/>, one not in any window, one with no size, and one on another UI thread than the
/// overlay's, whose element the overlay cannot touch. An element in an open popup is picked and marked; one in
/// another top-level window of the app is picked and reported but not marked, since the overlay covers one
/// window. The pick records the element and its ancestors outwards; Just my XAML does not apply.
/// </para>
/// </summary>
internal sealed class SelectHandleCommand : TapCommand
{
	public override string Verb => TapCommands.SelectHandle;

	public override string Serve(TapRequest request)
	{
		var parsed = ulong.TryParse(request.Arguments.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var handle);
		var target = parsed && handle != 0 ? TapHandles.Resolve(handle) : null;

		var selected = TapOverlay.Run(overlay =>
		{
			PointerModes.Countdown?.Cancel();

			var refusal = Refusal(target);
			if (refusal is not null)
			{
				TapLog.Write($"selecthandle {request.Arguments.Trim()}: {refusal}.");
				return false;
			}

			Pick.Current.TakeNamed((UIElement)target!);
			return true;
		});

		return selected ? "selected\n" : "none\n";
	}

	private static string? Refusal(object? target)
	{
		if (target is null) return "no live object has that handle";
		if (target is not UIElement element) return $"a {target.GetType().Name} is not an element";
		if (!element.CheckAccess()) return "the element is on another UI thread than the overlay";
		if (PresentationSource.FromVisual(element) is null) return "the element is not in any window";
		if (element.RenderSize.Width <= 0 || element.RenderSize.Height <= 0) return "the element has no laid-out size";

		return null;
	}
}

using System.Windows.Threading;

using RoseMcp.Tap.Protocol;
using RoseMcp.Xaml.Wpf.Tap.Overlay;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>select[ rulers][ all] myxaml|nomyxaml</c>: arms a pointer mode over the app and answers
/// <see cref="TapRows.Armed"/> with the extent it covers, in DIPs. Tokens, in any order: <c>all</c> counts every
/// visible element in the hit test rather than only what WPF routes input to; a mode's own word (<c>rulers</c>)
/// arms that mode, and none arms Select; <c>myxaml</c> and <c>nomyxaml</c> set Just my XAML, and a request that
/// says neither leaves the toolbar's setting as the person left it.
/// <para>
/// The capability names one item per <see cref="PointerModeTool"/>, so a mode added as a tool is declared here
/// without this file changing. The mode is set before the reply is written, because the host reads
/// <c>selection</c> next and needs it to say the mode it armed.
/// </para>
/// <para>
/// The extent is waited for here, on the pool thread serving the request, for at most five seconds: the
/// dispatcher has to have reached its layout priority after arming, and the thread doing that work is the one
/// this would block if it waited there. A timeout answers <c>armed 0 0</c>, which the host reports as an
/// overlay given no area.
/// </para>
/// </summary>
internal sealed class SelectCommand : TapCommand
{
	private static readonly TimeSpan ArrangeBound = TimeSpan.FromSeconds(5);

	public override string Verb => TapCommands.Select;

	public override IEnumerable<string> Capabilities => [TapCommands.Select + ":" + string.Join(",", PointerModes.WireNames)];

	public override string Serve(TapRequest request)
	{
		var tokens = request.Arguments.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
		var includeAll = tokens.Contains("all", StringComparer.Ordinal);
		var mode = PointerModes.Tools.FirstOrDefault(tool => tool.Mode != PointerMode.Select && tokens.Contains(tool.WireName, StringComparer.Ordinal))?.Mode
			?? PointerMode.Select;

		using var arranged = new ManualResetEventSlim();
		var width = 0;
		var height = 0;

		TapOverlay.EnsureUp();
		var armed = TapOverlay.Run(overlay =>
		{
			if (tokens.Contains("myxaml", StringComparer.Ordinal)) OverlayState.Current.JustMyXaml = true;
			if (tokens.Contains("nomyxaml", StringComparer.Ordinal)) OverlayState.Current.JustMyXaml = false;
			if (overlay is null || !PointerModes.Arm(overlay, mode, includeAll)) return false;

			overlay.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
			{
				var extent = overlay.Extent;
				width = (int)extent.Width;
				height = (int)extent.Height;
				arranged.Set();
			});
			return true;
		});

		if (!armed)
		{
			TapLog.Write($"'{request.Text}' armed nothing: no overlay is up, or no tool is that mode.");
		}
		else if (!arranged.Wait(ArrangeBound))
		{
			TapLog.Write($"'{request.Text}' armed, but the app's UI thread did not reach layout within {ArrangeBound.TotalSeconds} s.");
			width = height = 0;
		}

		return TapRows.Armed(width, height) + "\n";
	}
}

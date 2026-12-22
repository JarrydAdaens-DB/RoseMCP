using System.Globalization;
using System.Windows;

using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>properties &lt;handle&gt;[ all]</c>: one element's dependency properties, with values, provenance and
/// whether each can be changed live, read on the element's own dispatcher. <c>all</c> adds the properties still
/// at the framework's default.
/// <para>
/// Declares <see cref="TapCommands.PropertiesWritable"/> as well, and fills the writable field on every row:
/// WPF says outright which dependency properties are read-only, so the host can refuse an edit to one before
/// sending it rather than after it fails.
/// </para>
/// <para>
/// A handle the tap never issued, one whose object has gone, and one naming something that has no dependency
/// properties are all answered <see cref="TapRows.PropertiesError"/>, which the host reports as a chain it could
/// not read rather than an element with nothing set.
/// </para>
/// </summary>
internal sealed class PropertiesCommand : TapCommand
{
	private const string IncludeDefaults = " all";

	public override string Verb => TapCommands.Properties;

	public override IEnumerable<string> Capabilities => [TapCommands.Properties, TapCommands.PropertiesWritable];

	public override string Serve(TapRequest request)
	{
		var arguments = request.Arguments.Trim();
		var includeDefaults = arguments.EndsWith(IncludeDefaults, StringComparison.Ordinal);
		var number = includeDefaults ? arguments[..^IncludeDefaults.Length].Trim() : arguments;

		var known = ulong.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var handle);
		if (!known || TapHandles.Resolve(handle) is not DependencyObject element)
		{
			TapLog.Write($"No element to read properties of for '{request.Text}'.");
			return TapRows.PropertiesError + "\n";
		}

		var written = 0;
		var reply = UiThread.On(element, () => TapPropertyRows.Reply(element, includeDefaults, out written));
		TapLog.Write($"Served {written} propert(y/ies) for handle {handle}.");
		return reply;
	}
}

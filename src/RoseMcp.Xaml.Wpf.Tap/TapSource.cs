using System.Windows.Diagnostics;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// Where an object was declared in markup, as WPF's own XAML diagnostics recorded it.
/// <para>
/// WPF records a position only for markup loaded while its source-info switch was on, which takes XAML
/// diagnostics being enabled -- a debugger attached from the start, as when Rose launches the app -- and
/// <c>ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO</c> set. Markup an app loaded before Rose attached carries none, so
/// on an attach every answer here is the empty one, and a caller reports the field as not known rather than
/// inventing a position.
/// </para>
/// </summary>
internal static class TapSource
{
	/// <summary>A position that is not known: no file, line zero, column zero.</summary>
	public static readonly (string File, int Line, int Column) Unknown = (string.Empty, 0, 0);

	/// <summary>The file, line and column <paramref name="declared"/> came from, or <see cref="Unknown"/>.</summary>
	public static (string File, int Line, int Column) Of(object? declared)
	{
		if (declared is null) return Unknown;

		try
		{
			var info = VisualDiagnostics.GetXamlSourceInfo(declared);
			if (info?.SourceUri is not { } uri) return Unknown;

			var file = uri.IsAbsoluteUri && uri.IsFile ? uri.LocalPath : uri.ToString();
			return (file, Math.Max(info.LineNumber, 0), Math.Max(info.LinePosition, 0));
		}
		catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException)
		{
			return Unknown;
		}
	}
}

namespace RoseMcp.XamlDiff;

/// <summary>
/// The result of diffing two XAML versions: the edits to apply, and notes about anything detected but
/// not turned into an edit (a reorder, an ambiguous match), so nothing is silently dropped.
/// </summary>
public sealed record XamlDiffResult
{
	public IReadOnlyList<XamlEdit> Edits { get; init; } = [];

	public IReadOnlyList<string> Notes { get; init; } = [];

	/// <summary>
	/// The markup root's <c>x:Class</c>, or null where it declares none. Every address in <see cref="Edits"/> starts
	/// from the root by its element name, <c>Window[0]</c>, which every window's file shares; the class is what says
	/// whose markup it was.
	/// </summary>
	public string? RootClass { get; init; }
}

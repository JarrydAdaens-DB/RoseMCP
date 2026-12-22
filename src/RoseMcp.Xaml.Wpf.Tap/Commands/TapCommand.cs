namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// One command the WPF tap serves. Each is a class of its own in this folder, found by
/// <see cref="TapCommandTable"/> by reflection, so adding a command is adding a file: nothing else lists it.
/// <para>
/// A command declares what it serves in <see cref="Capabilities"/>, and the greeting's capability line is the
/// union of every command's, built in <see cref="TapCommandTable.Capabilities"/>. That is the only way a host
/// learns a command exists, and a host sends nothing the line does not name, so a command and the capability
/// that advertises it are declared in the same place and cannot drift apart.
/// </para>
/// <para>
/// <see cref="Serve"/> runs on a pool thread, never the UI thread: a command that touches the app gets onto the
/// right dispatcher itself, through <see cref="UiThread"/>. It must answer with something for every request it
/// serves, even <c>"\n"</c>, because an empty reply is how a host is told a command was not understood, and it
/// reads as a lost message.
/// </para>
/// </summary>
internal abstract class TapCommand
{
	/// <summary>The verb this command answers, as the first word of a request: <c>tree</c>, <c>properties</c>.</summary>
	public abstract string Verb { get; }

	/// <summary>
	/// The capability tokens this command adds to the greeting, each as it appears in the line: <c>tree</c>,
	/// <c>select:pick,rulers</c>, <c>properties.writable</c>. Two commands may each name items of the same
	/// command (<c>apply:SetProperty</c>, <c>apply:AddChild</c>); the line merges them. The verb alone by default.
	/// </summary>
	public virtual IEnumerable<string> Capabilities => [Verb];

	/// <summary>
	/// Whether this command answers <paramref name="request"/>: the verb alone, or the verb followed by a space or
	/// a newline. The separator is what keeps <c>select</c> from claiming <c>selecthandle 12</c>.
	/// </summary>
	public virtual bool Matches(string request) =>
		request.StartsWith(Verb, StringComparison.Ordinal)
			&& (request.Length == Verb.Length || request[Verb.Length] is ' ' or '\n');

	/// <summary>The reply to <paramref name="request"/>, which is never empty for a request this command serves.</summary>
	public abstract string Serve(TapRequest request);

	/// <summary>
	/// Forgets whatever this command holds for the session that is ending, on a <c>detach</c> or when the host's
	/// pipe closes. What the tap put up in the app stays: the toolbar outlives every session.
	/// </summary>
	public virtual void EndSession()
	{
	}
}

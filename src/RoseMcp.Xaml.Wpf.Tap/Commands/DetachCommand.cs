using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// <c>detach</c>: the host is leaving. Ends the session, answering <c>released</c> the first time on a connection
/// and <c>already released</c> after, since a host asks on detach and again as it disposes.
/// <para>
/// Ending a session forgets what the session held and nothing more. The toolbar, a pick and its mode stay in
/// the app, because they belong to the person using it rather than to the host, and the pipe stays open until
/// the host closes it.
/// </para>
/// </summary>
internal sealed class DetachCommand : TapCommand
{
	public override string Verb => TapCommands.Detach;

	public override string Serve(TapRequest request) =>
		request.Session.End() ? "released" : "already released";
}

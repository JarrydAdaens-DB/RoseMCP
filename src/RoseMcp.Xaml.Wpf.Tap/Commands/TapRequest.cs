namespace RoseMcp.Xaml.Wpf.Tap.Commands;

/// <summary>
/// One request as a command sees it: the body the host sent, without its id, and the session it came on.
/// </summary>
/// <param name="Text">The whole body: the verb, then its arguments after a space or on the lines after it.</param>
/// <param name="Verb">The verb of the command that matched it.</param>
/// <param name="Session">The connection the request came on, which a command ending the session ends.</param>
internal sealed record TapRequest(string Text, string Verb, TapSession Session)
{
	/// <summary>Everything after the verb and the one separator that follows it, or empty where there is nothing.</summary>
	public string Arguments => Text.Length > Verb.Length ? Text[(Verb.Length + 1)..] : string.Empty;
}

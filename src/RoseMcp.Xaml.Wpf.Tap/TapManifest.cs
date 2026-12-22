using RoseMcp.Tap.Protocol;

// Read by nothing on the in-box route, where the host knows these values itself; declared so the assembly
// says what it is in the same words a dropped-in tap does, and so a tap folder that somehow held it would
// refuse it by name rather than load a second WPF tap.
[assembly: RoseMcpTap(
	Name = "WPF",
	Module = "PresentationFramework.dll",
	Endpoint = "rosemcp-wpf-{pid}",
	EntryType = "RoseMcp.Xaml.Wpf.Tap.Tap",
	Protocol = TapGreeting.ProtocolVersion)]

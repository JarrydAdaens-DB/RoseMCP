using System.ComponentModel;

using Microsoft.Extensions.Hosting;

using ModelContextProtocol.Server;

using RoseMcp.Contracts;

namespace RoseMcp.LiveApp.Tools;

/// <summary>Facts about this live-app host and its target, for the broker's own bookkeeping.</summary>
[McpServerToolType]
public sealed class LiveAppInfoTools(LiveAppSessionHost host, LiveAppOptions options, IHostApplicationLifetime lifetime)
{
	/// <summary>How long after answering a detach a host that launched its target stops: long enough for the answer to be read.</summary>
	private static readonly TimeSpan LeaveAfter = TimeSpan.FromMilliseconds(250);

	[McpServerTool(
		Name = ToolNames.LiveAppInfo,
		Title = "Live-app host information",
		ReadOnly = true,
		Idempotent = true,
		OpenWorld = false,
		UseStructuredContent = true)]
	[Description("Host process id, the architecture it launched as, and whether it established its target.")]
	public LiveAppInfo Info() => host.CurrentInfo();

	[McpServerTool(
		Name = ToolNames.LiveAppDetach,
		Title = "Detach the debugger",
		ReadOnly = false,
		Destructive = false,
		Idempotent = true,
		OpenWorld = false,
		UseStructuredContent = true)]
	[Description("Detach the debugger, leaving the target running. Called before the host is closed.")]
	public LiveAppInfo Detach()
	{
		var info = host.DetachTarget();

		// A target this host launched is its child, and whoever closes the host ends its whole process tree. So it
		// leaves by itself, and the app is then nobody's child.
		var isParent = options.Target.Kind != LiveAppTargetKind.AttachProcess;
		if (isParent && info.State != LiveAppSessionState.Faulted)
		{
			_ = Task.Delay(LeaveAfter).ContinueWith(_ => lifetime.StopApplication(), TaskScheduler.Default);
		}

		return info;
	}
}

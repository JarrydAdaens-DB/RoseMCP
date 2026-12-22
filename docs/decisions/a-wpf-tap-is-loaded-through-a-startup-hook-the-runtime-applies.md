# A WPF tap is loaded through a startup hook the runtime applies

**Decision.** RoseMCP ships a WPF tap of its own, in-box, for WPF apps on .NET 8 or later, attached or
launched. To get it into an app that is already running, the live-app host asks the app's .NET runtime
to apply a startup hook, `RoseMcp.Xaml.Wpf.StartupHook`, through the runtime's diagnostics pipe
(`ApplyStartupHook`). The hook starts the tap contract's endpoint on `rosemcp-wpf-{pid}`, and from there
the host takes the
[dropped-in route](a-framework-ships-its-own-tap-and-hosts-the-endpoint-that-loads-it.md) unchanged:
it checks the pipe's server is the target, asks the endpoint to load `RoseMcp.Xaml.Wpf.Tap`, and the tap
connects back and greets. The rest is the session every tap has: the same pipe, rows and tools.

The parts of it, each chosen for a reason below:

- The host writes the one IPC request it needs by hand and bounds the wait itself.
- The tap is in-box and greets with exactly this host's protocol version, and no dropped-in tap may
  claim WPF.
- Two assemblies: the hook, loaded for good into the app's default load context, and the tap, loaded by
  the endpoint into a collectible one.
- The hook is applied from a copy in a folder named for its content under local application data,
  never from the install, and the endpoint loads taps from anywhere under that staging root.
- The endpoint stays listening in the app after RoseMCP leaves, so a later session applies nothing.
- A target the debugger holds stopped is refused rather than asked.
- .NET 5 to 7 and .NET Framework are refused by name.

**Why a startup hook.** WPF has no diagnostics endpoint of its own that loads code, as UWP's and WinUI's
`InitializeXamlDiagnosticsEx` does, and the case that matters is an app that is already running. Since
.NET 8 the runtime will apply a startup hook to a running process when asked over its diagnostics pipe,
which every CoreCLR app opens unless it is started with `DOTNET_EnableDiagnostics=0`. That is exactly
the missing piece: something already inside the app that can be asked to load code. The hook runs as
ordinary managed code on the runtime's diagnostics thread, with or without RoseMCP's debugger attached,
and one `net8.0-windows` build binds to whichever newer WPF the app runs.

**Why the hook starts the contract's endpoint rather than being the tap.** The runtime's hook contract
takes no arguments, and the tap needs the host's work folder, pipe and session key. The endpoint route
already carries those, checks the pipe's owner, and replaces a tap it can unload. A hook that only
starts the endpoint is the smallest thing that has to live in the app for good.

**Why two assemblies.** Nothing can unload the default load context, so whatever the runtime loads as a
hook is there until the app exits. Keeping WPF out of it, and the tap in a collectible context the
endpoint owns, is what lets a rebuilt tap replace the old one without restarting the app. `Stop()`
closes the tap's windows so the replacement can put up its own.

**Why the IPC request is written by hand.** The request is one fixed frame: the `DOTNET_IPC_V1` header,
the process command set and `ApplyStartupHook`, and the hook's path. Writing it takes the host no
package and lets it choose its own bound, which matters because a target the debugger holds stopped
does not answer at all until it runs again. A bounded wait that ends says why; an unbounded one is a
tool call that never returns.

**Why a stopped target is refused.** The runtime does not answer the request while the target is
stopped, and the tap would serve every request on a UI thread the stop holds. So a XAML call against a
stopped target is refused naming the stop, as it is for every framework, and the request that is sent
is bounded in case the target stops while it is in flight.

**Why in-box, at the exact version.** The tap ships with the host, so a version mismatch can only be a
stale copy, and exact matching refuses one by name rather than letting it read rows it was not written
for. Putting WPF among the frameworks no dropped-in tap may claim keeps a stray assembly in a tap folder
from quietly replacing it.

**Why staging, and a content-named folder.** Every app the hook was applied to holds the file open for
as long as it runs. Applied from the install, it would make the next deploy fail to overwrite it. So the
host copies both files to a folder named for their content first: the same build always stages to the
same folder, and a later build to a new one. The endpoint loads taps from anywhere under the staging
root, not only from its own folder, so an app that took the hook from one build is served the tap a
later build stages. Folders accumulate one per build that served a WPF app, so a host sweeps old ones
whose hook no app holds; Windows refuses to delete a loaded hook, which is how the sweep tells.

**Why the endpoint is left listening.** It cannot be taken out of the default load context, and it is
what lets a second session, or a second RoseMCP build, load the tap without applying anything again. It
answers only the app's own user, and the host checks the pipe's server is the target before it sends
anything, as for every endpoint.

**Why .NET 5 to 7 and .NET Framework are refused by name.** Before .NET 8 the runtime cannot apply a hook
to a running process, and .NET Framework has neither the hook nor the CoreCLR debugger. Each is refused
by name, read off the target's modules and its `coreclr.dll` version, rather than left to fail as a
timeout that says nothing.

**Why a launch takes the same route.** An app RoseMCP launches gets the hook the same way, once its
module list shows WPF and it has a window up, so there is one route to keep working, not two. The
launch adds only `ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO=1` to the child's environment. WPF reads that
variable once, before the first markup loads, and records each object's markup file and line only when
it is set. It does not ask for a debugger. So a launched app reports file and line, and an app attached
to after it loaded its markup does not, and says it does not. The variable is set on the host process
and inherited, because dbgshim passes an environment block to `CreateProcessW` as ANSI.

**Alternatives, and why each lost.**

- *A native injector, as Snoop does.* It loads a native DLL into the target that then starts the
  runtime's managed code by hand. It works on .NET Framework too, but it is per-architecture native code
  to build, sign and keep working against every runtime's hosting interfaces, and it does with a remote
  thread what the runtime now does when asked.
- *ICorDebug func-eval.* RoseMCP already holds a debugger, and evaluating `Assembly.LoadFrom` in the
  target would load the tap. But func-eval needs the target stopped at a safe point, runs on a thread the
  debugger hijacks, and can deadlock on any lock the stopped threads hold; RoseMCP's own evaluator runs
  no debuggee code by decision.
- *`DOTNET_STARTUP_HOOKS` at launch only.* It needs nothing from the runtime but an environment
  variable, and the same hook serves it. But it reaches only an app RoseMCP launched, and attaching to
  one already running is the case that matters.
- *The `Microsoft.Diagnostics.NETCore.Client` package.* It speaks the same protocol, but its request
  waits a fixed thirty seconds where the host needs its own bound, and it is a dependency for one frame.
- *A dropped-in tap.* WPF is a framework RoseMCP ships support for, and a dropped-in tap is versioned by
  a range and released apart from the host. For a tap that ships with the host, a range only lets a
  stale copy answer.

**What it does not change.** The native taps keep their own connector: injection, sandbox staging,
AppContainer grants and architecture matching apply only to them. The WPF tap is AnyCPU, so one copy
serves every host, and it sits in the install beside the debug hosts rather than in each
([hosts-and-deploy](../invariants/hosts-and-deploy.md)). A WPF app published trimmed, or started with
diagnostics disabled, cannot take the hook; the host says which when nothing listens.

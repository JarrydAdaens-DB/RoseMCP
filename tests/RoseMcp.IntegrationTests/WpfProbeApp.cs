using static RoseMcp.IntegrationTests.TestToolchain;

namespace RoseMcp.IntegrationTests;

/// <summary>
/// The WPF probe app, built once for the whole run, with the x64 live-app host and the WPF tap's two assemblies
/// it is read through.
/// <para>
/// A fixture of its own, like <see cref="WinUiProbeApp"/>, because a WPF test drives a process sharing nothing
/// with the other probes. It needs only the .NET SDK and a .NET 8 desktop runtime -- no C++ toolset, no developer
/// mode, no package registration -- so the one limit worth skipping on is a machine with no
/// <c>Microsoft.WindowsDesktop.App</c> 8.x to run the app on, since .NET 8 is the floor it proves.
/// </para>
/// <para>
/// Lazy: an assembly fixture is constructed before any test runs, so nothing here happens until a WPF test asks.
/// </para>
/// </summary>
public sealed class WpfProbeApp
{
	private readonly Lock _gate = new();
	private string? _executable;
	private string? _x86Executable;

	/// <summary>
	/// The probe's executable, built if this run has not built it yet. Skips the calling test where the machine has
	/// no .NET 8 desktop runtime.
	/// </summary>
	public async Task<string> TakeAsync(CancellationToken cancellationToken)
	{
		await Task.Yield();
		cancellationToken.ThrowIfCancellationRequested();

		lock (_gate)
		{
			if (_executable is not null) return _executable;

			var runtimes = RunProcess("dotnet", "--list-runtimes");
			var hasDesktop8 = runtimes.Output.Split('\n').Any(line => line.StartsWith("Microsoft.WindowsDesktop.App 8.", StringComparison.Ordinal));
			if (!hasDesktop8) MachineLimit.Reached("There is no Microsoft.WindowsDesktop.App 8.x runtime to run the WPF probe app on.");

			EnsureX64HostBuilt();

			var project = Path.Combine(RepositoryRoot(), "tests", "apps", "wpf", "Rose.ProbeApp.Wpf.csproj");
			var build = RunProcess("dotnet", $"build \"{project}\" -c {Configuration()} -v:minimal -nologo");
			if (build.ExitCode != 0)
			{
				throw new InvalidOperationException($"Building the WPF probe app failed (exit {build.ExitCode}):{Environment.NewLine}{build.Output}");
			}

			var exe = Path.Combine(RepositoryRoot(), "tests", "apps", "wpf", "bin", Configuration(), "net8.0-windows", "Rose.ProbeApp.Wpf.exe");
			if (!File.Exists(exe)) throw new FileNotFoundException("The WPF probe build reported success but produced no exe.", exe);

			foreach (var assembly in new[] { "RoseMcp.Xaml.Wpf.StartupHook", "RoseMcp.Xaml.Wpf.Tap" })
			{
				var built = Path.Combine(RepositoryRoot(), "src", assembly, "bin", Configuration(), "net8.0-windows", assembly + ".dll");
				if (!File.Exists(built)) throw new FileNotFoundException($"{assembly} was not built, so the WPF tap cannot be loaded.", built);
			}

			_executable = exe;
			return exe;
		}
	}

	/// <summary>
	/// The probe built for x86, a separate runtime-identifier build beside the AnyCPU one, with the x86 live-app
	/// host that serves it. Its own build because an AnyCPU app runs 64-bit on every machine this suite runs on,
	/// so a 32-bit WPF app -- which the install's x86 host exists to serve -- is never exercised otherwise. Skips
	/// the calling test where the machine has no x86 .NET 8 desktop runtime to run it on.
	/// </summary>
	public async Task<string> TakeX86Async(CancellationToken cancellationToken)
	{
		// The AnyCPU build first: it builds the tap's assemblies, which every host loads whatever its width.
		await TakeAsync(cancellationToken);

		lock (_gate)
		{
			if (_x86Executable is not null) return _x86Executable;

			// Where an x86 app looks: the variable first, then where the installer puts it.
			var x86Root = Environment.GetEnvironmentVariable("DOTNET_ROOT_X86") is { Length: > 0 } configured
				? configured
				: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet");
			var x86Dotnet = Path.Combine(x86Root, "dotnet.exe");
			var hasDesktop8 = File.Exists(x86Dotnet)
				&& RunProcess(x86Dotnet, "--list-runtimes").Output.Split('\n').Any(line => line.StartsWith("Microsoft.WindowsDesktop.App 8.", StringComparison.Ordinal));
			if (!hasDesktop8) MachineLimit.Reached("There is no x86 Microsoft.WindowsDesktop.App 8.x runtime to run the x86 WPF probe app on.");

			EnsureX86HostBuilt();

			var project = Path.Combine(RepositoryRoot(), "tests", "apps", "wpf", "Rose.ProbeApp.Wpf.csproj");
			var build = RunProcess("dotnet", $"build \"{project}\" -r win-x86 --self-contained false -c {Configuration()} -v:minimal -nologo");
			if (build.ExitCode != 0)
			{
				throw new InvalidOperationException($"Building the x86 WPF probe app failed (exit {build.ExitCode}):{Environment.NewLine}{build.Output}");
			}

			var exe = Path.Combine(RepositoryRoot(), "tests", "apps", "wpf", "bin", Configuration(), "net8.0-windows", "win-x86", "Rose.ProbeApp.Wpf.exe");
			if (!File.Exists(exe)) throw new FileNotFoundException("The x86 WPF probe build reported success but produced no exe.", exe);

			_x86Executable = exe;
			return exe;
		}
	}
}

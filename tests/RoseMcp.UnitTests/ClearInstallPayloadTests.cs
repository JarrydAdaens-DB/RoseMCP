using System.Diagnostics;

namespace RoseMcp.UnitTests;

/// <summary>
/// Clearing an install for the next one, with the copy of the WPF startup hook an open app has loaded sitting in it.
/// The staging folder is inside the default install root, and Windows refuses to delete a loaded image, so a clear that
/// tried would stop a deploy between taking the old install away and putting the new one down.
/// </summary>
public sealed class ClearInstallPayloadTests
{
	[Test]
	public async Task Clears_the_payload_and_leaves_the_hook_an_app_is_holding()
	{
		if (!OperatingSystem.IsWindows()) return;

		var root = Directory.CreateTempSubdirectory("rose-clear-").FullName;
		try
		{
			var hook = Path.Combine(root, "wpf-tap", "abc123", "hook.dll");
			foreach (var file in new[] { hook, Path.Combine(root, "tray", "RoseMcp.Tray.exe"), Path.Combine(root, "zz", "satellite.dll"), Path.Combine(root, "taps", "mine.dll"), Path.Combine(root, "settings.json"), Path.Combine(root, "RoseMcp.Server.exe") })
			{
				Directory.CreateDirectory(Path.GetDirectoryName(file)!);
				File.WriteAllText(file, "x");
			}

			using var held = new FileStream(hook, FileMode.Open, FileAccess.Read, FileShare.Read);

			var script = Path.Combine(RepositoryRoot(), "tools", "RoseMcp.Deploy.ps1");
			var start = new ProcessStartInfo("powershell.exe") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
			foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", $"$ErrorActionPreference = 'Stop'; . '{script}'; Clear-InstallPayload -Root '{root}'" })
			{
				start.ArgumentList.Add(argument);
			}

			using var process = Process.Start(start)!;
			var output = process.StandardOutput.ReadToEndAsync();
			var errors = await process.StandardError.ReadToEndAsync();
			await process.WaitForExitAsync();

			process.ExitCode.ShouldBe(0, errors + await output);
			File.Exists(hook).ShouldBeTrue();
			Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Order().ShouldBe(["settings.json", "taps", "wpf-tap"]);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	private static string RepositoryRoot()
	{
		var folder = new DirectoryInfo(AppContext.BaseDirectory);
		while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "RoseMcp.slnx"))) folder = folder.Parent;

		return folder?.FullName ?? throw new InvalidOperationException("No RoseMcp.slnx above the test binaries.");
	}
}

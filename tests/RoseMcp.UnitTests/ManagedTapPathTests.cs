using RoseMcp.Contracts;

namespace RoseMcp.UnitTests;

/// <summary>
/// Where a live-app host finds the WPF tap's files: an override folder, the install's <c>wpf-tap</c> folder beside
/// the per-architecture host folders, then a checkout's build output, in that order.
/// </summary>
public sealed class ManagedTapPathTests
{
	private const string File = "RoseMcp.Xaml.Wpf.Tap.dll";
	private const string Project = "RoseMcp.Xaml.Wpf.Tap";

	[Test]
	public void Finds_the_tap_in_the_install_folder_beside_the_host_folders()
	{
		var root = Directory.CreateTempSubdirectory("rosemcp-managedtap-").FullName;
		try
		{
			var host = Directory.CreateDirectory(Path.Combine(root, "live-app", "win-x64")).FullName;
			var installed = Touch(Path.Combine(root, "live-app", "wpf-tap", File));

			ManagedTapPath.Resolve(new ManagedTapLookup(null, host, File, Project)).ShouldBe(installed);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public void An_override_folder_holding_the_file_wins_and_one_that_does_not_is_passed_over()
	{
		var root = Directory.CreateTempSubdirectory("rosemcp-managedtap-").FullName;
		try
		{
			var host = Directory.CreateDirectory(Path.Combine(root, "live-app", "win-x64")).FullName;
			var installed = Touch(Path.Combine(root, "live-app", "wpf-tap", File));
			var configured = Touch(Path.Combine(root, "mine", File));

			ManagedTapPath.Resolve(new ManagedTapLookup(Path.GetDirectoryName(configured), host, File, Project)).ShouldBe(configured);
			ManagedTapPath.Resolve(new ManagedTapLookup(Path.Combine(root, "empty"), host, File, Project)).ShouldBe(installed);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public void Falls_back_to_a_checkouts_net8_build_output_and_to_nothing_outside_one()
	{
		var root = Directory.CreateTempSubdirectory("rosemcp-managedtap-").FullName;
		try
		{
			var host = Directory.CreateDirectory(Path.Combine(root, "src", "RoseMcp.LiveApp", "bin", "Debug", "net11.0-windows", "win-x64")).FullName;
			ManagedTapPath.Resolve(new ManagedTapLookup(null, host, File, Project)).ShouldBeNull();

			Touch(Path.Combine(root, "RoseMcp.slnx"));
			Touch(Path.Combine(root, "src", Project, "bin", "Debug", "net11.0", File));
			var built = Touch(Path.Combine(root, "src", Project, "bin", "Debug", "net8.0-windows", File));

			ManagedTapPath.Resolve(new ManagedTapLookup(null, host, File, Project)).ShouldBe(built);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	private static string Touch(string path)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		System.IO.File.WriteAllBytes(path, []);
		return Path.GetFullPath(path);
	}
}

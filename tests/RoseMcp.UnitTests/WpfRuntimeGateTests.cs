using RoseMcp.Contracts;

namespace RoseMcp.UnitTests;

/// <summary>
/// Which WPF apps the WPF tap can be loaded into: those whose runtime applies a startup hook to a running process,
/// .NET 8 and later, with .NET Framework and older .NET refused by name.
/// </summary>
public sealed class WpfRuntimeGateTests
{
	[Test]
	public void Refuses_a_dotnet_framework_app_by_its_clr_even_beside_the_native_wpf_image()
	{
		var refusal = WpfRuntimeGate.Refuse(["clr.dll", "wpfgfx_cor3.dll", "PresentationFramework.dll"], coreClrMajor: null).ShouldNotBeNull();

		refusal.ShouldContain(".NET Framework");
	}

	[Test]
	[Arguments(7, ".NET 7")]
	[Arguments(6, ".NET 6")]
	[Arguments(5, ".NET 5")]
	[Arguments(3, ".NET Core 3")]
	public void Refuses_a_runtime_older_than_eight_naming_it(int major, string named)
	{
		var refusal = WpfRuntimeGate.Refuse(["coreclr.dll", "PresentationFramework.dll"], major).ShouldNotBeNull();

		refusal.ShouldContain(named);
		refusal.ShouldContain(".NET 8 or later");
	}

	[Test]
	[Arguments(8)]
	[Arguments(10)]
	[Arguments(11)]
	public void Accepts_dotnet_eight_and_later(int major)
	{
		WpfRuntimeGate.Refuse(["coreclr.dll", "PresentationFramework.dll"], major).ShouldBeNull();
	}

	/// <summary>A single-file app links its runtime into its executable, so there is no coreclr.dll to read a version from.</summary>
	[Test]
	public void Lets_a_single_file_app_through_for_the_runtime_to_answer()
	{
		WpfRuntimeGate.Refuse(["wpfgfx_cor3.dll"], coreClrMajor: null).ShouldBeNull();
	}
}

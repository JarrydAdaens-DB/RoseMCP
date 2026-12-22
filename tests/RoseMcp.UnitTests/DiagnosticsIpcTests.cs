using RoseMcp.Contracts;

namespace RoseMcp.UnitTests;

/// <summary>
/// The <c>ApplyStartupHook</c> request RoseMCP writes to a .NET runtime's diagnostics pipe, byte for byte, and how
/// the runtime's replies read. The bytes are the ones the WPF spike sent to running .NET 8, 10 and 11 apps.
/// </summary>
public sealed class DiagnosticsIpcTests
{
	[Test]
	public void Writes_the_apply_startup_hook_request_the_runtime_reads()
	{
		var message = DiagnosticsIpc.ApplyStartupHook(@"C:\h.dll");

		// Header: magic, total size 42 (20 + 4 + 9 UTF-16 characters), command set 0x04, id 0x07, reserved.
		Convert.ToHexString(message.AsSpan(0, 20)).ShouldBe("444F544E45545F4950435F563100" + "2A00" + "04" + "07" + "0000");

		// Payload: the character count including the NUL, then the path in UTF-16LE with its NUL.
		Convert.ToHexString(message.AsSpan(20)).ShouldBe("09000000" + "43003A005C0068002E0064006C006C000000");
		message.Length.ShouldBe(42);
	}

	[Test]
	public void Refuses_a_path_too_long_for_one_message()
	{
		Should.Throw<ArgumentException>(() => DiagnosticsIpc.ApplyStartupHook(new string('a', 40_000)));
	}

	[Test]
	public void Reads_a_success_reply()
	{
		var reply = Reply(0x00, 0);

		DiagnosticsIpc.MessageSize(reply.AsSpan(0, 20)).ShouldBe(24);
		DiagnosticsIpc.ReadReply(reply).ShouldBe((true, 0u));
	}

	[Test]
	public void Reads_an_error_reply_with_its_hresult()
	{
		DiagnosticsIpc.ReadReply(Reply(0xFF, 0x80070057)).ShouldBe((false, 0x80070057u));
	}

	[Test]
	public void Recognises_nothing_that_is_not_a_diagnostics_reply()
	{
		var garbage = new byte[24];

		DiagnosticsIpc.MessageSize(garbage).ShouldBeNull();
		DiagnosticsIpc.ReadReply(garbage).ShouldBeNull();
	}

	private static byte[] Reply(byte id, uint hresult)
	{
		var reply = new byte[24];
		"DOTNET_IPC_V1\0"u8.CopyTo(reply);
		BitConverter.TryWriteBytes(reply.AsSpan(14, 2), (ushort)24);
		reply[16] = 0xFF;
		reply[17] = id;
		BitConverter.TryWriteBytes(reply.AsSpan(20, 4), hresult);
		return reply;
	}
}

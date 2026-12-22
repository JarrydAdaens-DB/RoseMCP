using System.Buffers.Binary;
using System.Text;

namespace RoseMcp.Contracts;

/// <summary>
/// The one message of the .NET runtime's diagnostics IPC protocol RoseMCP sends, <c>ApplyStartupHook</c>, and how
/// its reply reads. Written by hand rather than taken from <c>Microsoft.Diagnostics.NETCore.Client</c>, because
/// that package waits as long as the runtime takes and the host has to choose its own bound: a target stopped
/// under the debugger does not answer at all until it runs again.
/// <para>
/// Every message is a 20-byte header -- <c>DOTNET_IPC_V1</c> and a NUL, the whole message's size as a
/// little-endian <c>uint16</c>, a command set, a command id and two reserved bytes -- then a payload. The request
/// is command set 0x04 (process), id 0x07, with the hook's path as a <c>uint32</c> count of UTF-16 characters
/// including the terminating NUL, then those characters. The reply is command set 0xFF (server) with id 0x00
/// for success or 0xFF for an error, and a <c>uint32</c> HRESULT as its payload.
/// </para>
/// <para>
/// Here rather than in the live-app host so the unit suite can hold the bytes, which nothing but a running
/// .NET 8 process would otherwise check.
/// </para>
/// </summary>
public static class DiagnosticsIpc
{
	/// <summary>The size of every message's header.</summary>
	public const int HeaderSize = 20;

	/// <summary>The pipe a .NET process listens on for diagnostics IPC, with no <c>\\.\pipe\</c> prefix.</summary>
	public static string PipeName(int pid) => $"dotnet-diagnostic-{pid}";

	private static ReadOnlySpan<byte> Magic => "DOTNET_IPC_V1\0"u8;

	/// <summary>The request asking the runtime to load and run the startup hook at <paramref name="hookPath"/>.</summary>
	/// <exception cref="ArgumentException">The path is too long for a message, whose size is 16 bits.</exception>
	public static byte[] ApplyStartupHook(string hookPath)
	{
		var characters = Encoding.Unicode.GetBytes(hookPath + "\0");
		var size = HeaderSize + 4 + characters.Length;
		if (size > ushort.MaxValue) throw new ArgumentException($"A startup hook path of {hookPath.Length} characters does not fit in one diagnostics message.", nameof(hookPath));

		var message = new byte[size];
		Magic.CopyTo(message);
		BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(14), (ushort)size);
		message[16] = 0x04;
		message[17] = 0x07;
		BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(HeaderSize), (uint)(hookPath.Length + 1));
		characters.CopyTo(message, HeaderSize + 4);
		return message;
	}

	/// <summary>
	/// The size of the whole message a reply <paramref name="header"/> begins, or null when it is not a diagnostics
	/// IPC header at all.
	/// </summary>
	public static int? MessageSize(ReadOnlySpan<byte> header)
	{
		if (header.Length < HeaderSize || !header[..Magic.Length].SequenceEqual(Magic)) return null;

		int size = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
		return size < HeaderSize ? null : size;
	}

	/// <summary>
	/// What a whole reply <paramref name="message"/> says: whether the runtime accepted the request, and the HRESULT
	/// it gave. Null when it is not a reply this recognises.
	/// </summary>
	public static (bool Accepted, uint HResult)? ReadReply(ReadOnlySpan<byte> message)
	{
		if (MessageSize(message) is not { } size || message.Length < size || message[16] != 0xFF) return null;

		var hresult = size >= HeaderSize + 4 ? BinaryPrimitives.ReadUInt32LittleEndian(message[HeaderSize..]) : 0u;
		return message[17] switch
		{
			0x00 => (hresult == 0, hresult),
			0xFF => (false, hresult),
			_ => null,
		};
	}
}

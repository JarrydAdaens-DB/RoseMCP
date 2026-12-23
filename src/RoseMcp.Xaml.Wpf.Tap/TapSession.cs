using System.IO.Pipes;

using RoseMcp.Tap.Protocol;
using RoseMcp.Xaml.Wpf.Tap.Commands;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// One connection to a host: the pipe it named in the startup data, the greeting presenting its key, and a
/// reader thread answering every request on it until it closes.
/// <para>
/// The reader does I/O and nothing else. Each request is served on a pool thread, so a command waiting on a
/// busy UI thread does not hold up one that need not wait, and the host matches every reply to its request by
/// the id echoed in front of it, in whatever order they arrive. Writes are serialised, because two replies
/// interleaved on one stream are one corrupt frame. The pipe is opened for overlapped I/O, because on a handle
/// opened without it Windows serialises a write behind the read the reader is blocked in, and no reply would
/// ever leave.
/// </para>
/// <para>
/// Nothing a request does can end the app: a command that throws is logged and answered with an empty reply,
/// which the host reads as not served.
/// </para>
/// </summary>
internal sealed class TapSession : IDisposable
{
	private readonly NamedPipeClientStream _pipe;
	private readonly object _writeGate = new();
	private int _ended;

	private TapSession(NamedPipeClientStream pipe) => _pipe = pipe;

	/// <summary>The host's pipe this session answers on, without the <c>\\.\pipe\</c> prefix.</summary>
	public required string PipeName { get; init; }

	/// <summary>
	/// Connects to the host's pipe within <paramref name="bound"/> and greets it with <paramref name="key"/> and
	/// the capability line, before returning: the host waits a few seconds for the greeting and no longer.
	/// Throws when the pipe cannot be reached, which the endpoint reports to the host as the tap failing to start.
	/// </summary>
	public static TapSession Connect(string pipeName, string key, TimeSpan bound)
	{
		var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
		try
		{
			pipe.Connect((int)bound.TotalMilliseconds);
			TapWire.WriteMessage(pipe, TapGreeting.Write(key, TapCommandTable.Capabilities));
		}
		catch
		{
			pipe.Dispose();
			throw;
		}

		var session = new TapSession(pipe) { PipeName = pipeName };
		new Thread(session.Read) { IsBackground = true, Name = "rosemcp-wpf-tap-reader" }.Start();
		return session;
	}

	/// <summary>
	/// Ends the session: every command forgets what it held for it. True the first time, false after, which is
	/// how <c>detach</c> tells <c>released</c> from <c>already released</c>. The pipe stays open.
	/// </summary>
	public bool End()
	{
		if (Interlocked.Exchange(ref _ended, 1) != 0) return false;

		TapCommandTable.EndSession();
		TapLog.Write($"The session on {PipeName} ended.");
		return true;
	}

	/// <summary>
	/// Hangs up, without ending the session a second time: a caller replacing this session ends it first, and
	/// one that ended later, from the reader noticing the pipe go, would forget what the new session holds.
	/// </summary>
	public void Dispose()
	{
		Interlocked.Exchange(ref _ended, 1);
		_pipe.Dispose();
	}

	private void Read()
	{
		try
		{
			while (TapWire.ReadMessage(_pipe) is { } message)
			{
				if (!TapWire.TryReadFrame(message, out var id, out var body))
				{
					// A request with no id cannot be answered by id, so it gets the empty frame a host reads as not served.
					Write(string.Empty);
					continue;
				}

				// From now, not from when a pool thread is free: the host is already waiting, and an app that has used up
				// its pool would otherwise have the work run after the host gave up on it.
				var received = DateTime.UtcNow;
				ThreadPool.QueueUserWorkItem(_ => Write(TapWire.Frame(id, Serve(body, received))));
			}
		}
		catch (Exception exception)
		{
			TapLog.Write($"Reading {PipeName} stopped: {exception.Message}");
		}

		// The host closing its pipe ends the session exactly as a detach does: a host that was killed asks nothing.
		End();
	}

	private string Serve(string request, DateTime received)
	{
		var command = TapCommandTable.Find(request);
		if (command is null) return string.Empty;

		try
		{
			using var bound = UiThread.Request(received);
			return command.Serve(new TapRequest(request, command.Verb, this));
		}
		catch (UiThreadBusyException busy)
		{
			// Empty, as a host's own bound expiring would leave it: the host says it was not answered in time, and
			// the work it asked for never ran, so asking again later cannot do it twice.
			TapLog.Write($"'{command.Verb}' was not served: {busy.Message}.");
			return string.Empty;
		}
		catch (Exception exception)
		{
			TapLog.Write($"'{command.Verb}' failed: {exception}");
			return string.Empty;
		}
	}

	private void Write(string message)
	{
		try
		{
			lock (_writeGate) TapWire.WriteMessage(_pipe, message);
		}
		catch (Exception exception)
		{
			// Anything at all, because this runs on a pool thread of the app's, where an exception nobody catches ends the
			// app. Closing the pipe under a write throws OperationCanceledException as well as the two expected ones.
			TapLog.Write($"A reply on {PipeName} was not delivered: {exception.Message}");
		}
	}
}

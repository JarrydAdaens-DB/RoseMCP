using RoseMcp.Tap.Protocol;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// The last press of the toolbar's Ask chip, held for the host to collect: the in-box tap's <c>RoseTapAsk</c>
/// (<c>tap_surface.h</c>), with a lock of its own, so the <c>ask</c> command is answered on the pipe's thread
/// without the app's UI thread. The host asks once a second, and a reply that waited on a busy UI thread would
/// hold the pipe every other request comes through.
/// <para>
/// Only the toolbar writes it, and only on a person's click. What it holds is a description of what was on
/// screen -- a handle, a measurement in words, a colour -- and all it can make happen is a window opening with a
/// note the person still has to write and send.
/// </para>
/// <para>
/// The reply carries how long ago the press was made, because the toolbar outlives every session: a press made
/// while no host was connected is collected by the next one, and judged by when it was collected it would open a
/// window, hours later, about a question nobody is waiting on. The sequence keeps counting across a forgotten
/// press, so a host that collected press 3 before the pipe went is never handed a different press 3 afterwards.
/// </para>
/// </summary>
internal sealed class AskLatch
{
	private readonly object _gate = new();
	private long _sequence;
	private long _collected;
	private bool _pressed;
	private long _raisedTick;
	private string _kind = string.Empty;
	private string _readable = string.Empty;
	private ulong _element;
	private ulong _other;
	private string _colour = string.Empty;

	/// <summary>The one latch, shared by the chip that writes it and the command that reads it.</summary>
	public static AskLatch Current { get; } = new();

	/// <summary>Whether a press is waiting for the host, which is what keeps the chip lit.</summary>
	public bool Waiting
	{
		get
		{
			lock (_gate) return _pressed && _collected < _sequence;
		}
	}

	/// <summary>Records a press, replacing any the host has not collected: the latest press is the question.</summary>
	public void Raise(string kind, string readable, ulong element, ulong other, string colour)
	{
		lock (_gate)
		{
			_sequence++;
			_pressed = true;
			_raisedTick = Environment.TickCount64;
			_kind = kind;
			_readable = readable;
			_element = element;
			_other = other;
			_colour = colour;
		}
	}

	/// <summary>
	/// The latest press as a reply row, or <c>none</c>. <paramref name="seen"/> is the sequence the host already
	/// holds, which is how the toolbar learns its press arrived: <paramref name="arrived"/> says whether this read
	/// is the one that told it so, since the chip that lit on the press goes back to rest then. The row repeats
	/// until <see cref="Forget"/>; the host tells one press from the next by its sequence.
	/// </summary>
	public string Reply(long seen, out bool arrived)
	{
		lock (_gate)
		{
			arrived = false;
			if (!_pressed) return "none\n";

			if (seen >= _sequence && _collected < _sequence)
			{
				_collected = _sequence;
				arrived = true;
			}

			var age = Environment.TickCount64 - _raisedTick;
			return TapRows.Ask(_sequence, _kind, _readable, _element, _other, _colour, age) + "\n";
		}
	}

	/// <summary>
	/// Forgets the press, because the session it was for has ended. A later host starts from nothing, or the next
	/// session to connect would open a window about a question nobody asked it. The count is kept, so the next
	/// press is numbered after every one before it.
	/// </summary>
	public void Forget()
	{
		lock (_gate)
		{
			_pressed = false;
			_collected = _sequence;
			_raisedTick = 0;
			_kind = string.Empty;
			_readable = string.Empty;
			_element = 0;
			_other = 0;
			_colour = string.Empty;
		}
	}
}

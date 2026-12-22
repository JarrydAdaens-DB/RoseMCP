namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// One property a live edit changed on an element that was already in the app.
/// </summary>
/// <param name="Handle">The element's handle.</param>
/// <param name="Property">The property as the edit named it: <c>FontSize</c>, <c>Grid.Row</c>.</param>
/// <param name="Old">What the property said before, rendered as a property read renders it; empty where it had no value.</param>
/// <param name="New">The value the edit sent, or empty for a property it cleared.</param>
/// <param name="When">When the edit was applied, on the wall clock, which is what a tag's "2 min ago" is counted from.</param>
internal sealed record TapChange(ulong Handle, string Property, string Old, string New, DateTime When);

/// <summary>
/// One element the change marks outline: its changes, newest last, and when its ten minutes on screen began.
/// </summary>
/// <param name="Handle">The element's handle, which the mark looks up each time it is placed rather than holding the element.</param>
/// <param name="Changes">At most <see cref="TapChanges.MaxChangesPerElement"/> changes, oldest first.</param>
/// <param name="Since">
/// When this mark's lifetime started, in <see cref="Environment.TickCount64"/> milliseconds: the newest change to
/// its element, or the press that switched the marks back on.
/// </param>
internal sealed record TapChangeMark(ulong Handle, IReadOnlyList<TapChange> Changes, long Since);

/// <summary>
/// What this session's live edits changed, for the change marks: kept per element, the oldest let go past
/// <see cref="MaxElements"/>, and forgotten when the session ends.
/// <para>
/// Kept here rather than in the overlay, because the overlay is per window and may not be up when an apply
/// lands -- the app can be between windows, or showing none yet -- while what a session changed belongs to the
/// session. The Changes tool reads it and draws; the apply command writes it, on the UI thread of the batch, in
/// the same dispatch as the batch, so a mark drawn at once is drawn against the tree the edits just made.
/// </para>
/// <para>
/// Only a property set or cleared on an element already in the app is recorded: an element a batch built is the
/// change itself, and the properties it was built with were never different on anybody's screen. The host keeps
/// its own record of every edit that took, structural ones included, which is what the XAML view reads.
/// </para>
/// <para>
/// Locked, because an apply records on its batch's UI thread, a session ends on a pool thread, and the tool
/// reads on the overlay's UI thread, which in an app with several UI threads need not be the same one.
/// <see cref="Changed"/> is raised outside the lock, on whichever thread made the change.
/// </para>
/// </summary>
internal static class TapChanges
{
	/// <summary>How many elements are marked at once: a batch that restyles a whole window should not cover it in tags.</summary>
	public const int MaxElements = 24;

	/// <summary>How many changes each element remembers. The tag says the newest and how many other properties changed.</summary>
	public const int MaxChangesPerElement = 8;

	/// <summary>How long a mark stays up after it was drawn: long enough to go and look after an agent says what it did.</summary>
	public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

	private static readonly object Gate = new();
	private static readonly Dictionary<ulong, Entry> Marked = [];

	/// <summary>Raised after a record, a restart or a forget, on the thread that made it.</summary>
	public static event Action? Changed;

	/// <summary>
	/// Takes what one apply changed. A change to an element already marked appends to it and starts its ten
	/// minutes again; the element marked longest ago is let go while there are more than <see cref="MaxElements"/>.
	/// </summary>
	public static void Record(IReadOnlyList<TapChange> changes)
	{
		if (changes.Count == 0) return;

		var now = Environment.TickCount64;
		lock (Gate)
		{
			foreach (var change in changes)
			{
				if (change.Handle == 0) continue;

				if (!Marked.TryGetValue(change.Handle, out var entry)) Marked[change.Handle] = entry = new Entry();

				entry.Since = now;
				entry.Changes.Add(change);
				if (entry.Changes.Count > MaxChangesPerElement) entry.Changes.RemoveAt(0);
			}

			while (Marked.Count > MaxElements)
			{
				var oldest = Marked.MinBy(pair => pair.Value.Since).Key;
				Marked.Remove(oldest);
			}
		}

		Changed?.Invoke();
	}

	/// <summary>
	/// Starts every mark's ten minutes again from now, because the marks were switched on: the person pressing
	/// the switch is asking to see them, and a switch that turned on to show nothing would read as broken.
	/// </summary>
	public static void Restart()
	{
		var now = Environment.TickCount64;
		lock (Gate)
		{
			foreach (var entry in Marked.Values) entry.Since = now;
		}

		Changed?.Invoke();
	}

	/// <summary>
	/// Drops every change, because the session the edits were made in has ended. The switch is left where it is:
	/// it is the person's, and a later session's changes are marked or not as they left it.
	/// </summary>
	public static void Forget()
	{
		lock (Gate)
		{
			if (Marked.Count == 0) return;

			Marked.Clear();
		}

		Changed?.Invoke();
	}

	/// <summary>Every marked element as it stands, copied, so a reader on another thread is never handed a list that moves.</summary>
	public static IReadOnlyList<TapChangeMark> Snapshot()
	{
		lock (Gate)
		{
			return [.. Marked.Select(pair => new TapChangeMark(pair.Key, [.. pair.Value.Changes], pair.Value.Since))];
		}
	}

	private sealed class Entry
	{
		public List<TapChange> Changes { get; } = [];

		public long Since { get; set; }
	}
}

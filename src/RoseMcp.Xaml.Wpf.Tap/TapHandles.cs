using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// The numbers the tap hands the host for objects in the app: an element in a tree row, a candidate under a
/// pick, a value a property row reports by handle. A handle is stable for as long as its object lives and is
/// never given to another, so a host holding one either reaches the same object or learns it is gone.
/// <para>
/// Weak in both directions. The object-to-handle table is a <see cref="ConditionalWeakTable{TKey, TValue}"/>,
/// which compares by reference and lets the object go; the handle-to-object table holds a weak reference, so
/// handing out a handle never keeps an element alive after the app let it go.
/// </para>
/// <para>
/// Numbered from <see cref="First"/>, above every 32-bit value, rather than from one. Zero means "no element" on
/// the wire, and a small number is what a test that means "not an element" sends: from one, the first root
/// window would be handle 1, and <c>selecthandle 1</c> would select it.
/// </para>
/// <para>
/// One table for the life of this copy of the tap, across sessions, so a host that reconnects finds the handles
/// it was given still meaning what they meant.
/// </para>
/// </summary>
internal static class TapHandles
{
	/// <summary>The first handle issued.</summary>
	public const ulong First = 0x1_0000_0000;

	private static readonly ConditionalWeakTable<object, StrongBox<ulong>> Issued = new();
	private static readonly ConcurrentDictionary<ulong, WeakReference<object>> Objects = new();
	private static long _next = (long)First - 1;

	/// <summary>The handle for <paramref name="target"/>, issuing one the first time it is asked for.</summary>
	public static ulong For(object target) =>
		Issued.GetValue(target, Issue).Value;

	/// <summary>The object behind <paramref name="handle"/>, or null where it was never issued or the object has gone.</summary>
	public static object? Resolve(ulong handle)
	{
		if (!Objects.TryGetValue(handle, out var reference)) return null;
		if (reference.TryGetTarget(out var target)) return target;

		Objects.TryRemove(handle, out _);
		return null;
	}

	/// <summary>
	/// Forgets the handles whose objects have gone. Cheap enough to call before a tree reply, and the only thing
	/// that keeps the handle-to-object table from growing with every element the app ever showed.
	/// </summary>
	public static void Sweep()
	{
		foreach (var (handle, reference) in Objects)
		{
			if (!reference.TryGetTarget(out _)) Objects.TryRemove(handle, out _);
		}
	}

	private static StrongBox<ulong> Issue(object target)
	{
		var handle = (ulong)Interlocked.Increment(ref _next);
		Objects[handle] = new WeakReference<object>(target);
		return new StrongBox<ulong>(handle);
	}
}

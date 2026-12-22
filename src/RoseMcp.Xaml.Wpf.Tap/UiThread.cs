using System.Windows;
using System.Windows.Threading;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// How a command gets onto the thread that owns what it touches. A WPF object belongs to the dispatcher that
/// made it, and a WPF app may run windows on more than one UI thread, so there is no single UI thread to post
/// to: a command runs on the dispatcher of the object it addresses.
/// <para>
/// Inline where the caller is already on that dispatcher, because waiting on a dispatcher from its own thread
/// is a deadlock. Otherwise <see cref="Dispatcher.Invoke(Action, DispatcherPriority)"/> at
/// <see cref="DispatcherPriority.Normal"/>, which waits as long as the app takes: the host's own bound covers
/// the request, and a reply that arrives after it gave up is dropped by its id.
/// </para>
/// <para>
/// Never from <c>Tap.Start</c> or <c>Tap.Stop</c>, which run on the endpoint's thread and must not wedge it
/// behind a busy app. Those post with <see cref="Post"/>.
/// </para>
/// </summary>
internal static class UiThread
{
	/// <summary>The app's main dispatcher, or null in a process with no WPF <see cref="Application"/>.</summary>
	public static Dispatcher? Main => Application.Current?.Dispatcher;

	/// <summary>The dispatcher that owns <paramref name="target"/>, or null for an object any thread may touch.</summary>
	public static Dispatcher? Of(object target) => (target as DispatcherObject)?.Dispatcher;

	/// <summary>
	/// Runs <paramref name="work"/> on <paramref name="dispatcher"/> and returns what it returned, inline when
	/// already there. A null dispatcher runs it on the calling thread, which is right for an object no
	/// dispatcher owns. An exception thrown by the work is rethrown here, on the caller's thread.
	/// </summary>
	public static T Run<T>(Dispatcher? dispatcher, Func<T> work)
	{
		if (dispatcher is null || dispatcher.CheckAccess()) return work();

		return dispatcher.Invoke(work, DispatcherPriority.Normal);
	}

	/// <summary>
	/// Runs <paramref name="work"/> on the dispatcher that owns <paramref name="target"/>, inline when already
	/// there. The common case of <see cref="Run{T}(Dispatcher?, Func{T})"/>.
	/// </summary>
	public static T On<T>(object target, Func<T> work) => Run(Of(target), work);

	/// <summary>
	/// Queues <paramref name="work"/> on <paramref name="dispatcher"/> and returns at once, for a caller that must
	/// not wait. False where there is no dispatcher, or it has shut down, so nothing was queued.
	/// </summary>
	public static bool Post(Dispatcher? dispatcher, Action work)
	{
		if (dispatcher is null || dispatcher.HasShutdownStarted) return false;

		dispatcher.BeginInvoke(work, DispatcherPriority.Normal);
		return true;
	}
}

using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// How a command gets onto the thread that owns what it touches. A WPF object belongs to the dispatcher that
/// made it, and a WPF app may run windows on more than one UI thread, so there is no single UI thread to post
/// to: a command runs on the dispatcher of the object it addresses.
/// <para>
/// Inline where the caller is already on that dispatcher, because waiting on a dispatcher from its own thread
/// is a deadlock. Otherwise queued at <see cref="DispatcherPriority.Normal"/> and waited for, but only until the
/// request's <see cref="RequestBound"/> runs out: work the UI thread has not started by then is withdrawn and
/// never runs, and the caller gets a <see cref="UiThreadBusyException"/>. Withdrawn rather than left queued,
/// because the host stops waiting a little after this bound, and work it has given up on that runs later anyway
/// is an edit applied after the host reported it failed -- and applied twice when the caller sends it again.
/// Work that has started is waited for until it ends, since it cannot be stopped halfway.
/// </para>
/// <para>
/// Never from <c>Tap.Start</c> or <c>Tap.Stop</c>, which run on the endpoint's thread and must not wedge it
/// behind a busy app. Those post with <see cref="Post"/>.
/// </para>
/// </summary>
internal static class UiThread
{
	/// <summary>
	/// How long one request may wait, in all, for UI threads to start its work. Below the host's bound on a reply,
	/// fifteen seconds, so that a request the UI thread never reached is answered as withdrawn while the host is
	/// still listening, rather than run after it has stopped.
	/// </summary>
	public static readonly TimeSpan RequestBound = TimeSpan.FromSeconds(10);

	// When the request this pool thread is serving stops waiting for UI threads. Per thread, because a request is
	// served start to finish on one pool thread, and a request touching two dispatchers shares one bound.
	[ThreadStatic]
	private static DateTime? _deadline;

	/// <summary>The app's main dispatcher, or null in a process with no WPF <see cref="Application"/>.</summary>
	public static Dispatcher? Main => Application.Current?.Dispatcher;

	/// <summary>The dispatcher that owns <paramref name="target"/>, or null for an object any thread may touch.</summary>
	public static Dispatcher? Of(object target) => (target as DispatcherObject)?.Dispatcher;

	/// <summary>
	/// Starts the bound for a request served on this thread, counted from when it was <paramref name="received"/>, and
	/// ends it when disposed. Work queued outside one
	/// is bounded by <see cref="RequestBound"/> on its own.
	/// </summary>
	public static IDisposable Request(DateTime received)
	{
		_deadline = received + RequestBound;
		return new RequestScope();
	}

	/// <summary>
	/// Runs <paramref name="work"/> on <paramref name="dispatcher"/> and returns what it returned, inline when
	/// already there. A null dispatcher runs it on the calling thread, which is right for an object no
	/// dispatcher owns. An exception thrown by the work is rethrown here, on the caller's thread. Throws
	/// <see cref="UiThreadBusyException"/> when the UI thread did not start the work within the request's bound,
	/// and then the work never runs. <paramref name="atMost"/> gives up sooner than that.
	/// </summary>
	public static T Run<T>(Dispatcher? dispatcher, Func<T> work, TimeSpan? atMost = null)
	{
		if (dispatcher is null || dispatcher.CheckAccess()) return work();

		var result = default(T)!;
		ExceptionDispatchInfo? failure = null;

		// Caught inside the operation and rethrown here, because an exception escaping queued work is the app's
		// unhandled exception rather than the caller's, and most apps die of one.
		var operation = dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
		{
			try
			{
				result = work();
			}
			catch (Exception exception)
			{
				failure = ExceptionDispatchInfo.Capture(exception);
			}
		}));

		var remaining = (_deadline ?? DateTime.UtcNow + RequestBound) - DateTime.UtcNow;
		if (atMost < remaining) remaining = atMost.Value;
		var status = operation.Wait(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);

		// Abort succeeds only while the operation is still queued; one the UI thread picked up meanwhile runs to the end.
		if (status == DispatcherOperationStatus.Pending && operation.Abort()) throw new UiThreadBusyException(atMost ?? RequestBound);

		if (operation.Wait() == DispatcherOperationStatus.Aborted)
		{
			throw new InvalidOperationException("The app's UI thread shut down before it ran the request.");
		}

		failure?.Throw();
		return result;
	}

	/// <summary>
	/// Runs <paramref name="work"/> on the dispatcher that owns <paramref name="target"/>, inline when already
	/// there. The common case of <see cref="Run{T}(Dispatcher?, Func{T}, TimeSpan?)"/>.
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

	private sealed class RequestScope : IDisposable
	{
		public void Dispose() => _deadline = null;
	}
}


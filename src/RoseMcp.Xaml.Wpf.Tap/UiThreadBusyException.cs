namespace RoseMcp.Xaml.Wpf.Tap;

/// <summary>
/// The app's UI thread did not start a request's work within <see cref="UiThread.RequestBound"/>, so the work
/// was withdrawn and nothing of it ran.
/// </summary>
internal sealed class UiThreadBusyException(TimeSpan bound)
	: TimeoutException($"the app's UI thread was busy for {bound.TotalSeconds:0} s and never started the request, so it was withdrawn and nothing of it ran");

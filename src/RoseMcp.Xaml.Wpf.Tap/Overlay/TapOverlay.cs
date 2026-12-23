using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The overlay over one window of the app: the <see cref="Toolbar"/>, the <see cref="MarksLayer"/> under it,
/// and the <see cref="InputFilter"/> on the window's UI thread, kept over the window as it moves, resizes,
/// changes DPI and is minimised and restored. Every <see cref="OverlayTool"/> attaches to it.
/// <para>
/// One at a time, for the life of this copy of the tap: <see cref="Install"/> is idempotent and a session
/// ending leaves it alone, because the toolbar belongs to the person using the app rather than to the host
/// that came and went -- as the in-box tap's overlay outlives every session. It goes when this copy of the tap
/// is stopped, so a replacement can put up its own, or when the window it covers is closed; the next session
/// puts it up again over whichever window is chosen then.
/// </para>
/// <para>
/// Everything here is touched on the window's UI thread and nowhere else. A command reaches it through
/// <see cref="Run{T}"/>.
/// </para>
/// </summary>
internal sealed class TapOverlay
{
	/// <summary>
	/// How often, and how many times, an install that found no UI thread or no window to cover looks again: an app
	/// still starting has neither yet, and one behind a splash screen or a sign-in can take minutes to show the
	/// window the toolbar belongs over. Bounded, so a process that never shows one is not polled for its life.
	/// </summary>
	private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);
	private const int RetryLimit = 300;

	private static readonly object Gate = new();
	private static TapOverlay? _current;
	private static bool _stopped;
	private static DispatcherTimer? _retry;
	private static int _attempts;
	private static Timer? _awaitDispatcher;
	private static int _dispatcherAttempts;

	private readonly HwndSourceHook _follow;
	private readonly Action _chrome;
	private readonly EventHandler _surfaceGone;
	private readonly List<OverlayTool> _attached = [];
	private Int32Rect _client;
	private bool _closed;

	private TapOverlay(HwndSource target)
	{
		Target = target;
		TargetHandle = target.Handle;
		Dispatcher = target.Dispatcher;
		_client = Win32.ClientOnScreen(TargetHandle) ?? new Int32Rect(0, 0, 1, 1);

		var chips = new Dictionary<ToolbarChipKind, ChipTool>();
		foreach (var tool in OverlayTools.All)
		{
			foreach (var (kind, chip) in Guard.Run($"{tool.GetType().Name}'s chips", () => tool.Chips.ToList(), []))
			{
				if (chips.ContainsKey(kind)) TapLog.Write($"Two overlay tools take the {kind} chip; {tool.GetType().Name} has it.");
				chips[kind] = chip;
			}
		}

		Marks = new MarksLayer(TargetHandle, _client);
		Toolbar = new Toolbar(this, chips, Marks.Source.Handle);
		Input = new InputFilter(this, target.RootVisual as UIElement);

		_follow = FollowTarget;
		_chrome = () => Guard.Run("toolbar redraw", Toolbar.Chrome);
		_surfaceGone = (_, _) => Guard.Run("overlay teardown", Close);
	}

	/// <summary>The overlay that is up, or null. Read from any thread; use it only on its <see cref="Dispatcher"/>.</summary>
	public static TapOverlay? Current
	{
		get
		{
			lock (Gate) return _current;
		}
	}

	/// <summary>The UI thread of the window the overlay covers, and of every surface it put up.</summary>
	public Dispatcher Dispatcher { get; }

	/// <summary>The window the overlay covers.</summary>
	public HwndSource Target { get; }

	/// <summary>That window's handle.</summary>
	public nint TargetHandle { get; }

	/// <summary>The toolbar.</summary>
	public Toolbar Toolbar { get; }

	/// <summary>The click-through layer marks are drawn on.</summary>
	public MarksLayer Marks { get; }

	/// <summary>The pointer: watched always, captured while a tool has armed it.</summary>
	public InputFilter Input { get; }

	/// <summary>The state every chip is drawn from, which outlives this overlay.</summary>
	public OverlayState State => OverlayState.Current;

	/// <summary>Raised after the overlay has followed the window to a new position, size or DPI, so a tool can place what it drew again.</summary>
	public event Action? Moved;

	/// <summary>Device pixels per DIP on the target, on each axis.</summary>
	public Vector Scale
	{
		get
		{
			var matrix = Target.IsDisposed ? Matrix.Identity : Target.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
			return new Vector(matrix.M11 > 0 ? matrix.M11 : 1.0, matrix.M22 > 0 ? matrix.M22 : 1.0);
		}
	}

	/// <summary>The target's client area in its DIPs: the space the toolbar is placed in and every mark is drawn in.</summary>
	public Size Extent
	{
		get
		{
			var scale = Scale;
			return new Size(_client.Width / scale.X, _client.Height / scale.Y);
		}
	}

	/// <summary>A point in the target's client DIPs, on the screen in device pixels.</summary>
	public Point ClientToScreen(Point dips)
	{
		var scale = Scale;
		return new Point(_client.X + (dips.X * scale.X), _client.Y + (dips.Y * scale.Y));
	}

	/// <summary>
	/// Puts the overlay up over the app's chosen window, unless one is already up. Never waits: it runs on the
	/// endpoint's thread when the tap starts, and queues the work on the app's UI thread, so a busy app cannot
	/// wedge the endpoint every later host comes in through.
	/// </summary>
	public static void Install()
	{
		lock (Gate) _stopped = false;

		var dispatcher = UiThread.Main ?? AnyAppDispatcher();
		if (dispatcher is null)
		{
			AwaitDispatcher();
			return;
		}

		PostInstall(dispatcher);
	}

	private static void PostInstall(Dispatcher dispatcher)
	{
		if (!UiThread.Post(dispatcher, () => Guard.Run("install", () => InstallHere(dispatcher))))
		{
			TapLog.Write("The overlay was not put up: the app's UI thread has shut down.");
		}
	}

	/// <summary>
	/// Looks for a UI thread to put the overlay up on, once a second off the UI thread, because a process with no
	/// <see cref="Application"/> and no WPF window yet has no dispatcher a timer of WPF's could run on. Stops when
	/// one appears, when <see cref="RetryLimit"/> runs out, or when the tap is stopped.
	/// </summary>
	private static void AwaitDispatcher()
	{
		lock (Gate)
		{
			if (_stopped || _awaitDispatcher is not null) return;

			_dispatcherAttempts = 0;
			_awaitDispatcher = new Timer(_ => Guard.Run("waiting for a UI thread", LookForDispatcher), null, RetryInterval, RetryInterval);
		}

		TapLog.Write("No WPF UI thread to put the overlay on yet; looking again every second.");
	}

	private static void LookForDispatcher()
	{
		lock (Gate)
		{
			if (_stopped || _awaitDispatcher is null) return;
		}

		var dispatcher = UiThread.Main ?? AnyAppDispatcher();
		var attempts = Interlocked.Increment(ref _dispatcherAttempts);
		if (dispatcher is null && attempts <= RetryLimit) return;

		StopAwaitingDispatcher();
		if (dispatcher is null)
		{
			TapLog.Write($"The overlay was not put up: the process started no WPF UI thread within {RetryLimit} s.");
			return;
		}

		PostInstall(dispatcher);
	}

	private static void StopAwaitingDispatcher()
	{
		Timer? timer;
		lock (Gate)
		{
			timer = _awaitDispatcher;
			_awaitDispatcher = null;
		}

		timer?.Dispose();
	}

	/// <summary>
	/// Takes the overlay down for good in this copy of the tap, which is being stopped: stops looking for a
	/// window and closes whatever is up, each on its own thread, without waiting.
	/// </summary>
	public static void Shutdown()
	{
		TapOverlay? overlay;
		DispatcherTimer? retry;
		lock (Gate)
		{
			_stopped = true;
			overlay = _current;
			retry = _retry;
			_retry = null;
		}

		StopAwaitingDispatcher();
		if (retry is not null) UiThread.Post(retry.Dispatcher, retry.Stop);
		if (overlay is not null) UiThread.Post(overlay.Dispatcher, () => Guard.Run("overlay teardown", overlay.Close));
	}

	/// <summary>
	/// Runs <paramref name="work"/> on the overlay's UI thread and returns its answer, with the overlay, or with
	/// null where none is up -- then on the app's main dispatcher, or the calling thread in a process with none.
	/// How a command reaches the toolbar and the marks.
	/// </summary>
	public static T Run<T>(Func<TapOverlay?, T> work)
	{
		var dispatcher = Current?.Dispatcher ?? UiThread.Main;
		return UiThread.Run(dispatcher, () => work(Current is { _closed: false } open ? open : null));
	}

	/// <summary>
	/// Takes this overlay down: every tool detaches, the filter stops watching, the window hook goes and both
	/// windows close. Runs when the tap is stopped and when either window or the target is destroyed. Safe to
	/// call more than once.
	/// </summary>
	public void Close()
	{
		if (_closed) return;

		_closed = true;
		lock (Gate)
		{
			if (_current == this) _current = null;
		}

		State.Changed -= _chrome;
		Toolbar.Source.Disposed -= _surfaceGone;
		Marks.Source.Disposed -= _surfaceGone;
		Target.Disposed -= _surfaceGone;

		foreach (var tool in _attached) Guard.Run($"{tool.GetType().Name} detaching", () => tool.Detach(this));
		_attached.Clear();

		Input.Close();
		if (!Target.IsDisposed) Target.RemoveHook(_follow);
		Toolbar.Close();
		Marks.Close();
		TapLog.Write("The overlay was taken down.");
		LookForNextWindow();
	}

	// A sign-in or splash window closes as the main window opens, and the toolbar went with it. The app's next window
	// is looked for by the same once-a-second retry an app still starting gets, so nothing is created while this
	// window is still closing. Does nothing where the tap is what is being stopped.
	private void LookForNextWindow()
	{
		var dispatcher = Dispatcher.HasShutdownStarted ? UiThread.Main : Dispatcher;
		if (dispatcher is null || dispatcher.HasShutdownStarted) return;

		UiThread.Post(dispatcher, () => Guard.Run("looking for the next window", () => Retry(dispatcher)));
	}

	/// <summary>
	/// Puts the overlay up now where none is and the app has a window for it, waiting for the UI thread. For a request
	/// that needs one: an app that kept no window open for longer than the retry lasts has none until it is asked.
	/// </summary>
	public static void EnsureUp()
	{
		if (Current is not null || (UiThread.Main ?? AnyAppDispatcher()) is not { } dispatcher) return;

		UiThread.Run(dispatcher, () =>
		{
			Guard.Run("install", () => InstallHere(dispatcher));
			return true;
		});
	}

	private void Open()
	{
		Toolbar.Source.Disposed += _surfaceGone;
		Marks.Source.Disposed += _surfaceGone;
		Target.Disposed += _surfaceGone;
		Target.AddHook(_follow);
		State.Changed += _chrome;

		foreach (var tool in OverlayTools.All)
		{
			Guard.Run($"{tool.GetType().Name} attaching", () =>
			{
				tool.Attach(this);
				_attached.Add(tool);
			});
		}

		Toolbar.Chrome();
		Follow();
		TapLog.Write($"The overlay is up over window 0x{TargetHandle:X} ({Target.RootVisual?.GetType().Name}), {_client.Width}x{_client.Height} px at scale {Scale.X}.");
	}

	/// <summary>
	/// Moves the marks layer over the target's client area and the toolbar back inside it, or hides both while
	/// the target is minimised or hidden: an owned window is hidden with its owner on minimise, but the toolbar
	/// is owned by the layer rather than the target, so neither is left to Windows.
	/// </summary>
	private void Follow()
	{
		if (_closed || Target.IsDisposed) return;

		var hidden = Win32.IsIconic(TargetHandle) || !Win32.IsWindowVisible(TargetHandle);
		if (hidden)
		{
			Toolbar.Show(false);
			Marks.Show(false);
			return;
		}

		if (Win32.ClientOnScreen(TargetHandle) is { Width: > 0, Height: > 0 } client)
		{
			_client = client;
			Marks.Cover(client);
		}

		Marks.Show(true);
		Toolbar.Place();
		Toolbar.Show(true);
		Guard.Run("move listener", () => Moved?.Invoke());
	}

	private nint FollowTarget(nint window, int message, nint wParam, nint lParam, ref bool handled)
	{
		switch (message)
		{
			case Win32.WmWindowPosChanged:
			case Win32.WmSize:
			case Win32.WmMove:
				Guard.Run("following the window", Follow);
				break;

			// Shown, and a new DPI, are settled only after this message is handled: WPF re-scales the window as it handles it.
			case Win32.WmShowWindow:
			case Win32.WmDpiChanged:
				Dispatcher.BeginInvoke(() => Guard.Run("following the window", Follow), DispatcherPriority.Loaded);
				break;
		}

		return 0;
	}

	private static void InstallHere(Dispatcher dispatcher)
	{
		lock (Gate)
		{
			if (_stopped) return;
			if (_current is { _closed: false } up)
			{
				// Said, because it is the one sign a later session's install ran at all when there is nothing to show for it.
				TapLog.Write($"The overlay is already up over window 0x{up.TargetHandle:X}; nothing more is put up.");
				return;
			}
		}

		var target = ChooseTarget(dispatcher);
		if (target is null)
		{
			Retry(dispatcher);
			return;
		}

		StopRetrying();

		// Stopped is checked again where the overlay is published, because Stop runs on the endpoint's thread and
		// can land while the windows are being built: Shutdown then saw nothing to close and CloseAll listed the
		// surfaces before they existed, so an overlay published now would outlive the copy of the tap that made it.
		var overlay = new TapOverlay(target);
		bool stopped;
		lock (Gate)
		{
			stopped = _stopped;
			if (!stopped) _current = overlay;
		}

		if (stopped)
		{
			overlay.Close();
			return;
		}

		overlay.Open();
	}

	private static void Retry(Dispatcher dispatcher)
	{
		lock (Gate)
		{
			if (_stopped || _retry is not null) return;

			_attempts = 0;
			_retry = new DispatcherTimer(RetryInterval, DispatcherPriority.Background, (_, _) => Guard.Run("install retry", () =>
			{
				_attempts++;
				if (_attempts > RetryLimit)
				{
					StopRetrying();
					TapLog.Write($"The overlay was not put up: the app showed no window to cover within {RetryLimit} s.");
					return;
				}

				InstallHere(dispatcher);
			}), dispatcher);
		}

		TapLog.Write("No window to put the overlay over yet; looking again every second.");
	}

	private static void StopRetrying()
	{
		DispatcherTimer? retry;
		lock (Gate)
		{
			retry = _retry;
			_retry = null;
		}

		retry?.Stop();
	}

	/// <summary>
	/// The window the toolbar goes over: the app's main window when it has one that is up, else the largest
	/// visible top-level window on this thread. Never assumes an <see cref="Application"/>, which an app that
	/// hosts WPF in something else does not have.
	/// </summary>
	private static HwndSource? ChooseTarget(Dispatcher dispatcher)
	{
		var app = Application.Current;
		var ownsApp = app is not null && app.Dispatcher == dispatcher;
		if (ownsApp && app!.MainWindow is { } main && PresentationSource.FromVisual(main) is HwndSource mainSource && Usable(mainSource)) return mainSource;

		HwndSource? best = null;
		var bestArea = 0L;
		foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>())
		{
			if (source.Dispatcher != dispatcher || !Usable(source)) continue;
			if (Win32.ClientOnScreen(source.Handle) is not { } client) continue;

			var area = (long)client.Width * client.Height;
			if (area <= bestArea) continue;

			best = source;
			bestArea = area;
		}

		return best;
	}

	/// <summary>A window the toolbar can go over: up, top-level, not a popup, a tooltip or one of the tap's own.</summary>
	private static bool Usable(HwndSource source)
	{
		if (source.IsDisposed || source.Handle == 0 || source.RootVisual is null) return false;
		if (TapSurfaces.Owns(source) || !Win32.IsWindowVisible(source.Handle)) return false;

		var style = (long)Win32.GetWindowLongPtr(source.Handle, Win32.GwlStyle);
		var exStyle = (long)Win32.GetWindowLongPtr(source.Handle, Win32.GwlExStyle);
		var isChild = (style & Win32.WsChild) != 0;
		var isUnactivatable = (exStyle & Win32.WsExNoActivate) != 0;
		var isPopup = source.RootVisual.GetType().Name == "PopupRoot";
		return !isChild && !isUnactivatable && !isPopup;
	}

	/// <summary>
	/// A UI thread of the app's, found from the endpoint's thread in a process with no <see cref="Application"/>:
	/// the thread of any WPF window that is not the tap's. Read without that thread's lock, so a window being
	/// made as this looks may be missed; the install then finds none and waits for the next session.
	/// </summary>
	private static Dispatcher? AnyAppDispatcher()
	{
		try
		{
			foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>())
			{
				if (!TapSurfaces.Owns(source)) return source.Dispatcher;
			}
		}
		catch (InvalidOperationException exception)
		{
			TapLog.Write($"The app's WPF windows could not be listed from the endpoint's thread: {exception.Message}");
		}

		return null;
	}
}

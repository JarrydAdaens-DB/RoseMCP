using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The delayed select: the Delay chip, the menu that chooses the delay, and the countdown that runs on the chip
/// before Select arms -- the in-box tap's <c>RoseTimerTool</c> (<c>tap_tool_timer.h</c>).
/// <para>
/// It exists for the UI that has to be opened by hand before it can be picked: a flyout, a menu, a hover state.
/// Clicking Select arms the mode at once, with the pointer on the toolbar and the thing to inspect still closed.
/// With a delay set, the countdown captures nothing and puts nothing over the app, so the person spends it
/// opening what they want, and at zero Select arms exactly as the chip would have.
/// </para>
/// <para>
/// One <see cref="DispatcherTimer"/> decides when Select arms; the sweep and the digit only show it. WPF runs both
/// on the UI thread, so in a busy app the sweep stalls with it where the native one keeps turning, and the timer
/// still arms when its tick is served. Every way out of a countdown goes through <see cref="Finish"/>, which stops
/// both. The chip is never lit: the accent means a mode is taking the pointer, and a delay takes nothing -- the
/// delay shows on the icon, and the menu marks the current choice.
/// </para>
/// </summary>
internal sealed class DelayTool : OverlayTool, ISelectCountdown
{
	private static readonly SolidColorBrush SweepFill = OverlayLook.Brush(0xC0, 0xC2, 0x18, 0x5B);

	private RotateTransform _leftTurn = null!;
	private RotateTransform _rightTurn = null!;
	private TapOverlay? _overlay;
	private Grid? _sweep;
	private TextBlock? _digit;
	private DelayMenu? _menu;
	private DispatcherTimer? _timer;
	private Action? _dismiss;
	private Action? _followed;

	public bool IsRunning { get; private set; }

	public override IEnumerable<KeyValuePair<ToolbarChipKind, ChipTool>> Chips =>
	[
		new(ToolbarChipKind.Delay, new ChipTool { Clicked = OnChip, IsLit = () => false }),
	];

	public override void Attach(TapOverlay overlay)
	{
		_overlay = overlay;
		PointerModes.Countdown = this;

		_sweep = BuildSweep();
		overlay.Toolbar.Delay.Sweep.Children.Clear();
		overlay.Toolbar.Delay.Sweep.Children.Add(_sweep);

		// A countdown nobody can see is one nobody can cancel, and its menu would hang under a toolbar that is gone.
		_dismiss = () => Guard.Run("delay dismiss", Dismiss);
		_followed = () => Guard.Run("delay menu following the window", () =>
		{
			if (_menu is { IsOpen: true } menu && _overlay is { } open) menu.Place(open.Toolbar.Chip(ToolbarChipKind.Delay));
		});
		overlay.Toolbar.Collapsing += _dismiss;
		overlay.Moved += _followed;
	}

	public override void Detach(TapOverlay overlay)
	{
		if (!ReferenceEquals(_overlay, overlay)) return;

		Dismiss();
		overlay.Toolbar.Collapsing -= _dismiss;
		overlay.Moved -= _followed;
		_menu?.Dispose();
		_menu = null;

		// A timer belongs to the dispatcher it was made on, and the tool outlives the overlay: the next overlay may
		// be over a window on another UI thread, where a countdown on this one would tick on the wrong thread or,
		// once that thread has shut down, never.
		if (_timer is not null) _timer.Tick -= OnTick;
		_timer = null;
		_sweep = null;
		_digit = null;

		if (ReferenceEquals(PointerModes.Countdown, this)) PointerModes.Countdown = null;
		_overlay = null;
	}

	/// <summary>
	/// Starts the countdown for the delay in <see cref="OverlayState.DelaySeconds"/>. The caller has already left
	/// any pointer mode, so nothing is captured while it runs.
	/// </summary>
	public void Begin()
	{
		var seconds = OverlayState.Current.DelaySeconds;
		if (seconds <= 0 || IsRunning || _overlay is null) return;

		_menu?.Close();

		try
		{
			// Stopped before anything else on its tick: a DispatcherTimer has no one-shot mode, and a second tick
			// behind a slow arm would arm twice.
			_timer ??= new DispatcherTimer(DispatcherPriority.Normal, _overlay.Dispatcher);
			_timer.Tick -= OnTick;
			_timer.Tick += OnTick;
			_timer.Interval = TimeSpan.FromSeconds(seconds);

			IsRunning = true;
			if (_sweep is not null) _sweep.Visibility = Visibility.Visible;
			StartAnimations(seconds);
			_timer.Start();
		}
		catch (Exception exception)
		{
			TapLog.Write($"The countdown could not start: {exception}");
			Finish(false);
			return;
		}

		Notify();
		TapLog.Write($"Countdown of {seconds}s started.");
	}

	/// <summary>Stops a countdown without arming Select. Does nothing when none runs.</summary>
	public void Cancel()
	{
		if (!IsRunning) return;

		Finish(false);
		TapLog.Write("Countdown cancelled.");
	}

	/// <summary>Closes the menu and cancels any countdown: what the toolbar folding away means for this tool.</summary>
	private void Dismiss()
	{
		_menu?.Close();
		Cancel();
	}

	private void OnTick(object? sender, EventArgs e) => Guard.Run("countdown expiry", () => Finish(true));

	/// <summary>
	/// Every way out of a countdown, so none can leave the timer or the sweep running. Arming comes last, after
	/// the countdown is marked finished and everything is stopped: arming cancels any countdown, and called any
	/// earlier that cancel would find this one still running and finish it a second time from inside the first.
	/// </summary>
	private void Finish(bool expired)
	{
		var wasRunning = IsRunning;
		IsRunning = false;

		_timer?.Stop();
		StopAnimations();
		if (_sweep is not null) _sweep.Visibility = Visibility.Collapsed;

		if (wasRunning) Notify();

		if (expired && wasRunning && _overlay is { } overlay)
		{
			TapLog.Write("Countdown ended.");
			PointerModes.Arm(overlay, PointerMode.Select, PointerModes.IncludeAll);
		}
	}

	/// <summary>The chip is the way out of its own countdown, as the Select chip is; otherwise it opens or closes the menu.</summary>
	private void OnChip()
	{
		if (IsRunning)
		{
			Cancel();
			return;
		}

		if (_overlay is not { } overlay) return;

		_menu ??= new DelayMenu(overlay, Choose, () => Guard.Run("delay menu closed", Notify));
		if (_menu.IsOpen)
		{
			_menu.Close();
			return;
		}

		_menu.Open(overlay.Toolbar.Chip(ToolbarChipKind.Delay), OverlayState.Current.DelaySeconds);
		Notify();
	}

	/// <summary>Takes a choice from the menu. The toolbar puts the new stopwatch on the chip when the delay changes.</summary>
	private static void Choose(int seconds)
	{
		OverlayState.Current.DelaySeconds = seconds;
		TapLog.Write($"Select delay {(seconds > 0 ? seconds.ToString(CultureInfo.InvariantCulture) + "s" : "off")}.");
	}

	/// <summary>Holds the panel at full strength while the menu is open or a countdown runs, which happens with the pointer out in the app.</summary>
	private void Notify() => OverlayState.Current.TimerBusy = IsRunning || _menu is { IsOpen: true };

	/// <summary>
	/// The sweep: the time left as a wedge that starts whole and shrinks counter-clockwise from 12 o'clock to
	/// nothing. Two half-discs, each clipped to its own half of the chip and rotated, rather than one wedge whose
	/// geometry is rewritten: a rotation is a transform, the cheapest thing to animate.
	/// </summary>
	private Grid BuildSweep()
	{
		// Made here, on the overlay's thread: a tool is made on the endpoint's, and a transform belongs to the thread that made it.
		_leftTurn = new RotateTransform();
		_rightTurn = new RotateTransform();

		var sweep = OverlayWidgets.Plain(new Grid
		{
			Width = OverlayLook.ChipSize,
			Height = OverlayLook.ChipSize,
			IsHitTestVisible = false,
			Visibility = Visibility.Collapsed,
		});

		sweep.Children.Add(HalfDisc(right: true, _rightTurn));
		sweep.Children.Add(HalfDisc(right: false, _leftTurn));
		return sweep;
	}

	private static Grid HalfDisc(bool right, RotateTransform turn)
	{
		const double Centre = OverlayLook.ChipSize / 2.0;
		const double Radius = Centre - 1.0;

		var top = new Point(Centre, Centre - Radius);
		var bottom = new Point(Centre, Centre + Radius);

		var figure = new PathFigure { StartPoint = right ? top : bottom, IsClosed = true, IsFilled = true };
		figure.Segments.Add(new ArcSegment(right ? bottom : top, new Size(Radius, Radius), 0, false, SweepDirection.Clockwise, true));

		var geometry = new PathGeometry();
		geometry.Figures.Add(figure);
		geometry.Freeze();

		turn.CenterX = Centre;
		turn.CenterY = Centre;

		var disc = OverlayWidgets.Plain(new System.Windows.Shapes.Path
		{
			Data = geometry,
			Fill = SweepFill,
			Width = OverlayLook.ChipSize,
			Height = OverlayLook.ChipSize,
			RenderTransform = turn,
		});

		var half = OverlayWidgets.Plain(new Grid
		{
			Clip = new RectangleGeometry(new Rect(right ? Centre : 0.0, 0.0, Centre, OverlayLook.ChipSize)),
		});
		half.Children.Add(disc);
		return half;
	}

	/// <summary>
	/// Starts everything the countdown shows, on one length. The remaining wedge runs clockwise from 12 o'clock
	/// through an angle that falls from 360 to 0: while it is over 180 the right half is whole and the left half
	/// shrinks, by turning the left half-disc counter-clockwise out of its clip; after that the right half-disc
	/// turns out of its own clip the same way. The digit is a key frame a second, on the same clock as the sweep;
	/// stopping puts it back to the delay, which is the resting icon.
	/// </summary>
	private void StartAnimations(int seconds)
	{
		var whole = TimeSpan.FromSeconds(seconds);
		var half = TimeSpan.FromTicks(whole.Ticks / 2);

		var left = new DoubleAnimationUsingKeyFrames { Duration = whole };
		left.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
		left.KeyFrames.Add(new LinearDoubleKeyFrame(-180.0, KeyTime.FromTimeSpan(half)));
		_leftTurn.BeginAnimation(RotateTransform.AngleProperty, left);

		var right = new DoubleAnimationUsingKeyFrames { Duration = whole };
		right.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
		right.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(half)));
		right.KeyFrames.Add(new LinearDoubleKeyFrame(-180.0, KeyTime.FromTimeSpan(whole)));
		_rightTurn.BeginAnimation(RotateTransform.AngleProperty, right);

		_digit = FindDigit();
		if (_digit is null) return;

		var digit = new ObjectAnimationUsingKeyFrames { Duration = whole };
		for (var elapsed = 0; elapsed < seconds; elapsed++)
		{
			var text = (seconds - elapsed).ToString(CultureInfo.InvariantCulture);
			digit.KeyFrames.Add(new DiscreteObjectKeyFrame(text, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(elapsed))));
		}

		_digit.BeginAnimation(TextBlock.TextProperty, digit);
	}

	private void StopAnimations()
	{
		_leftTurn.BeginAnimation(RotateTransform.AngleProperty, null);
		_rightTurn.BeginAnimation(RotateTransform.AngleProperty, null);
		_digit?.BeginAnimation(TextBlock.TextProperty, null);
		_digit = null;
	}

	/// <summary>The number on the chip's stopwatch, which the toolbar draws in a badge for a delay; null for no delay.</summary>
	private TextBlock? FindDigit()
	{
		if (_overlay is null) return null;

		var icon = _overlay.Toolbar.Delay.Icon;
		return icon.Children.OfType<Grid>().SelectMany(host => host.Children.OfType<Border>()).Select(badge => badge.Child).OfType<TextBlock>().FirstOrDefault();
	}
}

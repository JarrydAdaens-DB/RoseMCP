using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shapes;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The Delay chip's menu: four choices -- no delay, 3, 5 and 10 seconds -- in a window of its own under the chip,
/// the in-box tap's delay menu (<c>tap_tool_timer.h</c>) drawn the same way.
/// <para>
/// A raw <see cref="HwndSource"/> owned by the toolbar, like the toolbar itself, but one that can be activated:
/// the toolbar never takes activation, so that a click on it leaves the app's menus open, and a menu nobody can
/// reach from the keyboard is half a menu. Opening it takes activation, so the arrows move between the choices,
/// Enter takes one and Escape leaves; closing gives activation back to the app if the menu still had it. That is
/// safe here and nowhere else on the toolbar, because the order is delay first, then the app's own flyout -- the
/// two are never open together.
/// </para>
/// <para>
/// While it is open, a press anywhere else on the app's UI thread -- the app, its popups, the toolbar, the Delay
/// chip itself -- is taken and closes the menu, as the in-box tap's transparent shield over the whole window does:
/// the press dismisses the menu and does nothing else. A switch to another app closes it too.
/// </para>
/// </summary>
internal sealed class DelayMenu
{
	/// <summary>The window title of the menu, which is also what UI Automation calls it.</summary>
	public const string Title = "RoseMCP delay menu";

	/// <summary>The choices, which are the Snipping Tool's.</summary>
	public static readonly int[] Choices = [0, 3, 5, 10];

	private const double MenuWidth = 168.0;
	private const double RowHeight = 28.0;
	private const double MenuGap = 6.0;
	private const int WmActivate = 0x0006;

	private static readonly System.Windows.Media.SolidColorBrush MenuBackground = OverlayLook.Brush(0xF0, 0x1C, 0x1C, 0x22);

	private readonly TapOverlay _overlay;
	private readonly Action<int> _chosen;
	private readonly Action _closed;
	private readonly List<(int Seconds, Button Button, Rectangle Bar)> _rows = [];
	private readonly HwndSourceHook _hook;
	private readonly InputManager _input;
	private bool _shielded;
	private bool _draining;

	/// <summary>Builds the menu's window, owned by the toolbar and hidden.</summary>
	/// <param name="overlay">The overlay whose toolbar owns it.</param>
	/// <param name="chosen">Called with the seconds of a choice taken; the menu has closed by then.</param>
	/// <param name="closed">Called whenever the menu closes, however it closed.</param>
	public DelayMenu(TapOverlay overlay, Action<int> chosen, Action closed)
	{
		_overlay = overlay;
		_chosen = chosen;
		_closed = closed;

		var rows = OverlayWidgets.Plain(new StackPanel { Orientation = Orientation.Vertical });
		KeyboardNavigation.SetDirectionalNavigation(rows, KeyboardNavigationMode.Cycle);
		foreach (var seconds in Choices) rows.Children.Add(Row(seconds));

		var menu = OverlayWidgets.Plain(new Border
		{
			Name = TapSurfaces.OverlayName,
			Background = MenuBackground,
			BorderBrush = OverlayLook.PanelBorder,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			Padding = new Thickness(0, 4, 0, 4),
			Width = MenuWidth,
			UseLayoutRounding = true,
			SnapsToDevicePixels = true,
			Child = rows,
		});
		System.Windows.Documents.TextElement.SetFontFamily(menu, OverlayLook.TextFont);
		System.Windows.Media.TextOptions.SetTextFormattingMode(menu, System.Windows.Media.TextFormattingMode.Display);

		// Escape leaves the menu as it would a flyout's; a press elsewhere does the same through the shield.
		menu.PreviewKeyDown += (_, e) => Guard.Run("delay menu key", () =>
		{
			if (e.Key != Key.Escape) return;

			e.Handled = true;
			Close();
		});

		var parameters = new HwndSourceParameters(Title)
		{
			WindowStyle = Win32.WsPopup,
			ExtendedWindowStyle = Win32.WsExToolWindow,
			UsesPerPixelTransparency = true,
			ParentWindow = overlay.Toolbar.Source.Handle,
			Width = 1,
			Height = 1,
		};

		Source = new HwndSource(parameters) { SizeToContent = SizeToContent.WidthAndHeight };
		_hook = OnMessage;
		Source.AddHook(_hook);
		TapSurfaces.Add(Source);
		Source.RootVisual = menu;

		_input = InputManager.Current;
	}

	/// <summary>The menu's window.</summary>
	public HwndSource Source { get; }

	/// <summary>Whether the menu is open.</summary>
	public bool IsOpen { get; private set; }

	/// <summary>
	/// Opens the menu under <paramref name="chip"/>, marks <paramref name="current"/>, takes activation and puts
	/// the keyboard on the current choice.
	/// </summary>
	public void Open(ToolbarChip chip, int current)
	{
		if (IsOpen || Source.IsDisposed) return;

		foreach (var (seconds, _, bar) in _rows) bar.Visibility = seconds == current ? Visibility.Visible : Visibility.Collapsed;

		IsOpen = true;
		AttachShield();
		Place(chip);
		Win32.ShowWindow(Source.Handle, Win32.SwShowNoActivate);

		// Refused harmlessly when another app has the foreground: the menu still works by pointer.
		SetForegroundWindow(Source.Handle);
		var focus = _rows.FirstOrDefault(row => row.Seconds == current).Button ?? _rows[0].Button;
		focus.Dispatcher.BeginInvoke(() => Guard.Run("delay menu focus", () => Keyboard.Focus(focus)), System.Windows.Threading.DispatcherPriority.Input);
	}

	/// <summary>Closes the menu, giving activation back to the app if the menu has it. Safe to call when it is closed.</summary>
	public void Close()
	{
		if (!IsOpen) return;

		IsOpen = false;
		if (!_draining) DetachShield();

		if (!Source.IsDisposed)
		{
			var hadActivation = GetForegroundWindow() == Source.Handle;
			Win32.ShowWindow(Source.Handle, Win32.SwHide);
			if (hadActivation) SetForegroundWindow(_overlay.TargetHandle);
		}

		Guard.Run("delay menu closed", _closed);
	}

	/// <summary>Moves the menu under <paramref name="chip"/> again, for a window that moved while it was open.</summary>
	public void Place(ToolbarChip chip)
	{
		if (Source.IsDisposed || chip.ScreenBounds() is not { } bounds) return;
		if (_overlay.Marks.FromScreen(bounds.TopLeft) is not { } at) return;

		// Under the chip, kept inside the window, and above it where there is no room below: a toolbar dragged to
		// the bottom edge would otherwise open its menu off the window.
		var extent = _overlay.Extent;
		var height = (RowHeight * Choices.Length) + 10.0;
		var top = at.Y + OverlayLook.ChipSize + MenuGap;
		if (top + height > extent.Height) top = at.Y - MenuGap - height;

		var left = Math.Clamp(at.X, 0.0, Math.Max(0.0, extent.Width - MenuWidth));
		top = Math.Clamp(top, 0.0, Math.Max(0.0, extent.Height - height));

		var screen = _overlay.ClientToScreen(new Point(left, top));
		Win32.SetWindowPos(
			Source.Handle,
			0,
			(int)Math.Round(screen.X),
			(int)Math.Round(screen.Y),
			0,
			0,
			Win32.SwpNoSize | Win32.SwpNoZOrder | Win32.SwpNoActivate | Win32.SwpNoOwnerZOrder);
	}

	/// <summary>Closes the window for good. Safe to call more than once.</summary>
	public void Dispose()
	{
		Close();
		_draining = false;
		DetachShield();
		TapSurfaces.Remove(Source);
		if (Source.IsDisposed) return;

		Source.RemoveHook(_hook);
		Source.Dispose();
	}

	/// <summary>
	/// A Button rather than a panel taking clicks, so a choice takes the keyboard, answers Enter and Space, and is
	/// named to a screen reader. Painted the way a chip is -- a wash over a fill nothing else paints -- with the
	/// accent bar on the current choice, as the Snipping Tool's own menu marks it.
	/// </summary>
	private Button Row(int seconds)
	{
		var face = OverlayWidgets.Plain(new Grid());

		var glow = OverlayWidgets.Plain(new Border { Background = OverlayLook.Wash, Opacity = 0, IsHitTestVisible = false });
		face.Children.Add(glow);

		var bar = OverlayWidgets.Plain(new Rectangle
		{
			Width = 3,
			Height = 14,
			RadiusX = 1.5,
			RadiusY = 1.5,
			Fill = OverlayLook.Accent,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(4, 0, 0, 0),
			Visibility = Visibility.Collapsed,
		});
		face.Children.Add(bar);

		var text = ToolbarWords.Delay(seconds);
		var label = OverlayWidgets.Label(text, 12, 0xE4);
		label.HorizontalAlignment = HorizontalAlignment.Left;
		label.Margin = new Thickness(10, 0, 0, 0);

		var content = OverlayWidgets.Plain(new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Margin = new Thickness(16, 0, 12, 0),
			VerticalAlignment = VerticalAlignment.Center,
		});
		content.Children.Add(OverlayWidgets.DelayIcon(seconds));
		content.Children.Add(label);
		face.Children.Add(content);

		var row = new Button
		{
			Content = face,
			Height = RowHeight,
			Padding = new Thickness(0),
			BorderThickness = new Thickness(0),
			MinWidth = 0,
			MinHeight = 0,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			HorizontalContentAlignment = HorizontalAlignment.Stretch,
			VerticalContentAlignment = VerticalAlignment.Stretch,
			Style = NeutralStyle.Instance,
			FocusVisualStyle = null,
		};
		AutomationProperties.SetName(row, text);

		// The keyboard's place is shown with the hover wash, since the focus rectangle is switched off with the rest of the template.
		void Wash() => glow.Opacity = row.IsPressed ? OverlayLook.PressWash : row.IsMouseOver || row.IsKeyboardFocused ? OverlayLook.HoverWash : 0;
		row.MouseEnter += (_, _) => Wash();
		row.MouseLeave += (_, _) => Wash();
		row.GotKeyboardFocus += (_, _) => Wash();
		row.LostKeyboardFocus += (_, _) => Wash();
		row.PreviewMouseLeftButtonDown += (_, _) => glow.Opacity = OverlayLook.PressWash;
		row.PreviewMouseLeftButtonUp += (_, _) => glow.Opacity = OverlayLook.HoverWash;
		row.LostMouseCapture += (_, _) => Wash();
		row.Click += (_, _) => Guard.Run("delay choice", () =>
		{
			Close();
			_chosen(seconds);
		});

		_rows.Add((seconds, row, bar));
		return row;
	}

	/// <summary>
	/// The shield: while the menu is open, a press anywhere on the app's UI thread that is not on the menu is taken
	/// before anything sees it, and closes the menu. The shield then stays up, with the menu closed, and takes every
	/// press and release until the press it took has come up -- the release too, because a release nothing pressed
	/// for is not harmless: an unhandled right-button release opens the app's own context menu, and an app's
	/// <c>MouseUp</c> handlers fire on it.
	/// </summary>
	private void Shield(object sender, PreProcessInputEventArgs e) => Guard.Run("delay menu shield", () =>
	{
		var input = e.StagingItem.Input;
		var routed = input.RoutedEvent;

		if (_draining)
		{
			var isButton = routed == Mouse.PreviewMouseDownEvent || routed == Mouse.PreviewMouseUpEvent
				|| routed == Stylus.PreviewStylusDownEvent || routed == Stylus.PreviewStylusUpEvent;
			if (isButton) e.Cancel();

			// The stylus's own release, or the mouse with every button up, ends it -- the second also covering a
			// release made over another window, which this thread never hears, at the next move.
			var isMouse = routed == Mouse.PreviewMouseUpEvent || routed == Mouse.PreviewMouseMoveEvent;
			var released = routed == Stylus.PreviewStylusUpEvent || (isMouse && NoButtonDown(input as MouseEventArgs));
			if (released) StopDraining();
			return;
		}

		if (!IsOpen) return;

		var isPress = routed == Mouse.PreviewMouseDownEvent || routed == Stylus.PreviewStylusDownEvent;
		if (!isPress) return;

		var source = (input as MouseEventArgs)?.MouseDevice.ActiveSource
			?? (input as StylusEventArgs)?.StylusDevice?.ActiveSource
			?? (input as TouchEventArgs)?.TouchDevice?.ActiveSource;
		if (ReferenceEquals(source, Source)) return;

		e.Cancel();
		_draining = true;
		Close();
	});

	/// <summary>
	/// Whether no mouse button is down once this event is through: the button a release names counts as up, whatever
	/// the device reports for it while the release is still being processed.
	/// </summary>
	private static bool NoButtonDown(MouseEventArgs? mouse)
	{
		if (mouse is null) return true;

		if (mouse is MouseButtonEventArgs button && button.ButtonState == MouseButtonState.Released)
		{
			// The button that came up is up; the others are read as they are.
			return OthersReleased(mouse, button.ChangedButton);
		}

		return OthersReleased(mouse, null);
	}

	private static bool OthersReleased(MouseEventArgs mouse, MouseButton? except)
	{
		MouseButton[] buttons = [MouseButton.Left, MouseButton.Right, MouseButton.Middle, MouseButton.XButton1, MouseButton.XButton2];
		foreach (var button in buttons)
		{
			if (button == except) continue;

			var state = button switch
			{
				MouseButton.Left => mouse.LeftButton,
				MouseButton.Right => mouse.RightButton,
				MouseButton.Middle => mouse.MiddleButton,
				MouseButton.XButton1 => mouse.XButton1,
				_ => mouse.XButton2,
			};
			if (state == MouseButtonState.Pressed) return false;
		}

		return true;
	}

	private void StopDraining()
	{
		_draining = false;
		if (!IsOpen) DetachShield();
	}

	private void AttachShield()
	{
		if (_shielded) return;

		_shielded = true;
		_input.PreProcessInput += Shield;
	}

	private void DetachShield()
	{
		if (!_shielded) return;

		_shielded = false;
		_input.PreProcessInput -= Shield;
	}

	/// <summary>Another app taking the foreground closes the menu, which nothing on this thread would otherwise hear.</summary>
	private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
	{
		var deactivated = message == WmActivate && (wParam & 0xFFFF) == 0;
		if (deactivated && IsOpen) Source.Dispatcher.BeginInvoke(() => Guard.Run("delay menu deactivated", Close));

		return 0;
	}

	[System.Runtime.InteropServices.DllImport("user32.dll")]
	[return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
	private static extern bool SetForegroundWindow(nint window);

	[System.Runtime.InteropServices.DllImport("user32.dll")]
	private static extern nint GetForegroundWindow();

	/// <summary>A Button template that paints nothing but its content, so no state of WPF's, the app's or a theme's colours a row.</summary>
	private static class NeutralStyle
	{
		public static readonly Style Instance = Build();

		private static Style Build()
		{
			var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
			presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
			presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch);

			// A clear background on the template's root, or the row takes the pointer only where its text is.
			var root = new FrameworkElementFactory(typeof(Border));
			root.SetValue(Border.BackgroundProperty, OverlayLook.Clear);
			root.AppendChild(presenter);

			var template = new ControlTemplate(typeof(Button)) { VisualTree = root };
			template.Seal();

			var style = new Style(typeof(Button));
			style.Setters.Add(new Setter(FrameworkElement.OverridesDefaultStyleProperty, true));
			style.Setters.Add(new Setter(Control.TemplateProperty, template));
			style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Arrow));
			style.Seal();
			return style;
		}
	}
}

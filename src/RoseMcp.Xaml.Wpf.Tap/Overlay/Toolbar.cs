using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The in-app toolbar: the in-box tap's bar (<c>BuildBar</c> in <c>tap_overlay.h</c>), in a window of its own
/// over the target.
/// <para>
/// A raw <see cref="HwndSource"/> rather than a <see cref="Window"/>, because a Window made in the app's
/// process joins <c>Application.Windows</c>, can become its <c>MainWindow</c>, keeps an app that shuts down
/// on its last window open, and takes the app's implicit Window style. A popup that is never activated
/// (<c>WS_EX_NOACTIVATE</c>), so a click on a chip leaves the app's own window active and its open menus open;
/// off the taskbar and Alt+Tab (<c>WS_EX_TOOLWINDOW</c>); layered with per-pixel transparency; and owned by the
/// marks layer, which the target owns, so Windows keeps it above both.
/// </para>
/// <para>
/// Placed in the target's client DIPs, as the native panel is placed on its canvas: centred at the top once,
/// on its first measurement, and never again, so a row appearing below grows it right and down under a first
/// row that stays put. The stored position is unclamped and clamped only on the way to the screen, so a drag
/// that runs past the edge does not set off again the moment the pointer turns round.
/// </para>
/// </summary>
internal sealed class Toolbar
{
	private readonly TapOverlay _overlay;
	private readonly IReadOnlyDictionary<ToolbarChipKind, ChipTool> _tools;
	private readonly Dictionary<ToolbarChipKind, ToolbarChip> _chips = [];
	private readonly Grid _root;
	private readonly Border _panel;
	private readonly StackPanel _rows;
	private readonly Border _thumb;
	private readonly Fader _fade;
	private readonly HwndSourceHook _hook;
	private double _dragLeft;
	private double _dragTop;
	private bool _placed;
	private bool _overPanel;
	private int _shownDelay = -1;
	private FrameworkElement? _dragHandle;
	private Point _dragStart;
	private Point _dragFrom;
	private bool _dragging;

	/// <summary>Builds the bar and its window, owned by <paramref name="owner"/>, hidden until <see cref="Show"/>.</summary>
	public Toolbar(TapOverlay overlay, IReadOnlyDictionary<ToolbarChipKind, ChipTool> tools, nint owner)
	{
		_overlay = overlay;
		_tools = tools;

		_rows = OverlayWidgets.Plain(new StackPanel { Orientation = Orientation.Vertical });
		_rows.Children.Add(BuildFirstRow());

		// Collapsed is the grip on its own in the same panel, so folding away changes nothing else. A clear
		// background is what makes the whole thumb take the drag rather than only its 2-DIP dots.
		_thumb = OverlayWidgets.Plain(new Border
		{
			Visibility = Visibility.Collapsed,
			Background = OverlayLook.Clear,
			Padding = new Thickness(8, 5, 8, 5),
			Child = OverlayWidgets.Dots(0xB8),
		});
		AttachDrag(_thumb, expandOnTap: true);

		var content = OverlayWidgets.Plain(new Grid());
		content.Children.Add(_rows);
		content.Children.Add(_thumb);

		_panel = OverlayWidgets.Plain(new Border
		{
			Background = OverlayLook.PanelBackground,
			BorderBrush = OverlayLook.PanelBorder,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			Child = content,
		});
		_fade = new Fader(_panel);
		_fade.Snap(OverlayLook.PanelFar);

		_root = OverlayWidgets.Plain(new Grid { Name = TapSurfaces.OverlayName, UseLayoutRounding = true, SnapsToDevicePixels = true });
		TextElement.SetFontFamily(_root, OverlayLook.TextFont);
		TextOptions.SetTextFormattingMode(_root, TextFormattingMode.Display);
		_root.Children.Add(_panel);

		_root.MouseEnter += (_, _) => Guard.Run("pointer entering the toolbar", () =>
		{
			_overPanel = true;
			UpdateFade();
		});
		_root.MouseLeave += (_, _) => Guard.Run("pointer leaving the toolbar", () =>
		{
			_overPanel = false;
			UpdateFade();
		});

		_panel.SizeChanged += (_, _) => Guard.Run("toolbar resize", OnPanelSized);

		var parameters = new HwndSourceParameters(ToolbarWords.ToolbarTitle)
		{
			WindowStyle = Win32.WsPopup,
			ExtendedWindowStyle = Win32.WsExNoActivate | Win32.WsExToolWindow,
			UsesPerPixelTransparency = true,
			ParentWindow = owner,
			Width = 1,
			Height = 1,
		};

		Source = new HwndSource(parameters) { SizeToContent = SizeToContent.WidthAndHeight };
		_hook = KeepInactive;
		Source.AddHook(_hook);
		TapSurfaces.Add(Source);

		var extent = overlay.Extent;
		_dragTop = OverlayLook.EdgeMargin;
		_dragLeft = extent.Width / 2.0;

		Source.RootVisual = _root;
		Chrome();
	}

	/// <summary>The toolbar's window.</summary>
	public HwndSource Source { get; }

	/// <summary>Whether the bar is folded to its thumb.</summary>
	public bool Collapsed => _thumb.Visibility == Visibility.Visible;

	/// <summary>
	/// Raised as the bar folds to its thumb, before it does. The Delay tool closes its menu and cancels a
	/// countdown here, because a countdown nobody can see is one nobody can cancel. Nothing else stops.
	/// </summary>
	public event Action? Collapsing;

	/// <summary>Whether the pointer is over the toolbar, which also holds the panel at full strength.</summary>
	public bool PointerOver => _overPanel;

	/// <summary>The chip <paramref name="kind"/>, for a tool that needs the element itself: to put a menu beside it, or to change its face.</summary>
	public ToolbarChip Chip(ToolbarChipKind kind) => _chips[kind];

	/// <summary>
	/// The Delay chip's face: a sweep slot under an icon slot, both centred in the chip. The toolbar keeps the
	/// stopwatch for <see cref="OverlayState.DelaySeconds"/> in <see cref="DelayFace.Icon"/>, rebuilding it when
	/// the delay changes; the Delay tool draws its countdown in <see cref="DelayFace.Sweep"/>.
	/// </summary>
	public DelayFace Delay { get; } = new();

	/// <summary>
	/// Adds a row under the first, for a tool whose controls come and go: the rulers' readouts, the zoom
	/// controls. A row that is shown widens the panel to the right and leaves the first row where it is. Rows
	/// stack in the order they are added; a tool hides its own with <see cref="UIElement.Visibility"/>.
	/// </summary>
	public void AddRow(UIElement row) => _rows.Children.Add(row);

	/// <summary>
	/// Draws every chip from <see cref="OverlayState"/> and the tools' rules: which is lit, which is enabled,
	/// and the Delay chip's face. A chip no tool has taken is disabled and says so. Then the panel's fade.
	/// </summary>
	public void Chrome()
	{
		var state = OverlayState.Current;
		foreach (var (kind, chip) in _chips)
		{
			if (!_tools.TryGetValue(kind, out var tool))
			{
				chip.Lit = false;
				chip.Enabled = false;
				chip.AutomationName = null;
				chip.Tip = ToolbarWords.Tip(kind) + ToolbarWords.NotOnWpf;
				continue;
			}

			chip.Tip = ToolbarWords.Tip(kind);
			chip.Lit = Guard.Run($"{kind} chip's lit rule", () => tool.IsLit?.Invoke() ?? ChipRules.Lit(kind, state), false);
			chip.Enabled = Guard.Run($"{kind} chip's enabled rule", () => tool.IsEnabled?.Invoke() ?? ChipRules.Enabled(kind, state), false);
		}

		if (_shownDelay != state.DelaySeconds)
		{
			_shownDelay = state.DelaySeconds;
			Delay.Icon.Children.Clear();
			Delay.Icon.Children.Add(OverlayWidgets.DelayIcon(state.DelaySeconds));
		}

		if (_tools.ContainsKey(ToolbarChipKind.Delay)) _chips[ToolbarChipKind.Delay].AutomationName = ToolbarWords.DelayName(state.DelaySeconds);

		UpdateFade();
	}

	/// <summary>Folds the bar to its thumb, or opens it again. Folding keeps every mode running: an armed select, the zoom and the change marks stay on.</summary>
	public void Collapse(bool collapse)
	{
		if (collapse == Collapsed) return;

		if (collapse) Guard.Run("collapse listener", () => Collapsing?.Invoke());

		_rows.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
		_thumb.Visibility = collapse ? Visibility.Visible : Visibility.Collapsed;
	}

	/// <summary>Holds the panel at full strength while it is in use or under the pointer, and lets it fade otherwise.</summary>
	public void UpdateFade() => _fade.To(OverlayState.Current.Busy || _overPanel ? OverlayLook.PanelNear : OverlayLook.PanelFar);

	/// <summary>
	/// Puts the window where the stored position says, clamped inside the target's client area. The upper
	/// bounds are floored at zero, so a panel wider than its window is pinned at the near edge rather than
	/// clamped into a range whose top is below its bottom.
	/// </summary>
	public void Place()
	{
		if (Source.IsDisposed) return;

		var extent = _overlay.Extent;
		var right = Math.Max(0.0, extent.Width - _panel.ActualWidth);
		var bottom = Math.Max(0.0, extent.Height - _panel.ActualHeight);
		var left = Math.Clamp(_dragLeft, 0.0, right);
		var top = Math.Clamp(_dragTop, 0.0, bottom);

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

	/// <summary>Shows the window without activating it, or hides it, as the target is shown or minimised.</summary>
	public void Show(bool shown)
	{
		if (Source.IsDisposed) return;

		var visible = Win32.IsWindowVisible(Source.Handle);
		if (visible == shown) return;

		Win32.ShowWindow(Source.Handle, shown ? Win32.SwShowNoActivate : Win32.SwHide);
	}

	/// <summary>Closes the window. Safe to call more than once.</summary>
	public void Close()
	{
		TapSurfaces.Remove(Source);
		if (Source.IsDisposed) return;

		Source.RemoveHook(_hook);
		Source.Dispose();
	}

	private Grid BuildFirstRow()
	{
		var bar = OverlayWidgets.Plain(new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Margin = new Thickness(4, 3, 4, 3),
			HorizontalAlignment = HorizontalAlignment.Left,
		});

		var grip = OverlayWidgets.Plain(new Border
		{
			Background = OverlayLook.Clear,
			Padding = new Thickness(3, 0, 3, 0),
			Child = OverlayWidgets.Dots(0x8C),
		});
		AttachDrag(grip, expandOnTap: false);

		Add(bar, grip);
		Add(bar, OverlayWidgets.RoseMark());

		// The face of the Delay chip, a sweep under an icon, as the timer tool builds it natively.
		var delayFace = OverlayWidgets.Plain(new Grid { Width = OverlayLook.ChipSize, Height = OverlayLook.ChipSize });
		delayFace.Children.Add(Delay.Sweep);
		delayFace.Children.Add(Delay.Icon);

		Add(bar, NewChip(ToolbarChipKind.Select, OverlayWidgets.SelectIcon()));
		Add(bar, NewChip(ToolbarChipKind.Delay, delayFace));
		Add(bar, NewChip(ToolbarChipKind.Rulers, OverlayWidgets.Glyph(OverlayWidgets.IconRulers, 12)));
		Add(bar, NewChip(ToolbarChipKind.JustMyXaml, OverlayWidgets.Glyph(OverlayWidgets.IconMyXaml, 12)));
		Add(bar, NewChip(ToolbarChipKind.Deselect, OverlayWidgets.Glyph(OverlayWidgets.IconDeselect, 12)));
		Add(bar, NewChip(ToolbarChipKind.Magnify, OverlayWidgets.Glyph(OverlayWidgets.IconZoom, 12)));
		Add(bar, NewChip(ToolbarChipKind.Changes, OverlayWidgets.ChangesIcon()));
		Add(bar, NewChip(ToolbarChipKind.Ask, OverlayWidgets.AskIcon()));

		// Two columns: the star column is the slack a wider row below makes, and it falls between the chips and Hide rather than after Hide.
		var row = OverlayWidgets.Plain(new Grid());
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

		Grid.SetColumn(bar, 0);
		row.Children.Add(bar);

		var hide = new ToolbarChip(OverlayWidgets.Glyph(OverlayWidgets.IconHide, 12), ToolbarWords.Hide);
		hide.Button.Margin = new Thickness(0, 3, 4, 3);
		hide.Clicked += () => Guard.Run("Hide", () => Collapse(true));
		Grid.SetColumn(hide.Button, 1);
		row.Children.Add(hide.Button);

		return row;
	}

	/// <summary>Adds to the chip strip with the native strip's 4-DIP spacing, which a WPF StackPanel does not have, as a left margin on all but the first.</summary>
	private static void Add(StackPanel bar, UIElement element)
	{
		if (bar.Children.Count > 0 && element is FrameworkElement framework)
		{
			var margin = framework.Margin;
			framework.Margin = new Thickness(margin.Left + 4, margin.Top, margin.Right, margin.Bottom);
		}

		bar.Children.Add(element);
	}

	private Button NewChip(ToolbarChipKind kind, UIElement content)
	{
		var chip = new ToolbarChip(content, ToolbarWords.Tip(kind));
		chip.Clicked += () => Guard.Run($"{kind} chip", () =>
		{
			if (_tools.TryGetValue(kind, out var tool)) tool.Clicked();
		});
		_chips[kind] = chip;
		return chip.Button;
	}

	private void OnPanelSized()
	{
		// Centred once, on the first measurement, because that is the first moment the width is a fact. Never
		// again: re-centring as a row appears would slide every chip sideways under the pointer reaching for one.
		if (!_placed && _panel.ActualWidth > 0)
		{
			_placed = true;
			_dragLeft = (_overlay.Extent.Width - _panel.ActualWidth) / 2.0;
			_dragTop = OverlayLook.EdgeMargin;
		}

		Place();
	}

	/// <summary>
	/// Makes <paramref name="handle"/> drag the toolbar. The mouse has no tap-or-drag manipulation in WPF, so it
	/// is built here: a press captures the mouse, movement past the system's drag distance is a drag, and a
	/// release with no drag is a tap, which on the thumb opens the bar again. Movement is read from the screen
	/// rather than the element, because the element moves with the window under the pointer.
	/// </summary>
	private void AttachDrag(FrameworkElement handle, bool expandOnTap)
	{
		handle.MouseLeftButtonDown += (_, e) => Guard.Run("drag start", () =>
		{
			if (Win32.Cursor() is not { } pointer) return;

			_dragHandle = handle;
			_dragStart = pointer;
			_dragFrom = new Point(_dragLeft, _dragTop);
			_dragging = false;
			handle.CaptureMouse();
			e.Handled = true;
		});

		handle.MouseMove += (_, _) => Guard.Run("drag", () =>
		{
			if (_dragHandle != handle || !handle.IsMouseCaptured) return;
			if (Win32.Cursor() is not { } pointer) return;

			var scale = _overlay.Scale;
			var dx = (pointer.X - _dragStart.X) / scale.X;
			var dy = (pointer.Y - _dragStart.Y) / scale.Y;
			var pastThreshold = Math.Abs(dx) >= SystemParameters.MinimumHorizontalDragDistance || Math.Abs(dy) >= SystemParameters.MinimumVerticalDragDistance;
			if (!_dragging && !pastThreshold) return;

			_dragging = true;
			_dragLeft = _dragFrom.X + dx;
			_dragTop = _dragFrom.Y + dy;
			Place();
		});

		handle.MouseLeftButtonUp += (_, e) => Guard.Run("drag end", () =>
		{
			if (_dragHandle != handle) return;

			var wasDrag = _dragging;
			_dragHandle = null;
			_dragging = false;
			handle.ReleaseMouseCapture();
			e.Handled = true;

			if (expandOnTap && !wasDrag) Collapse(false);
		});

		handle.LostMouseCapture += (_, _) =>
		{
			if (_dragHandle != handle) return;

			_dragHandle = null;
			_dragging = false;
		};
	}

	/// <summary>Refuses activation on a click, which <c>WS_EX_NOACTIVATE</c> alone does not do for every kind of press.</summary>
	private static nint KeepInactive(nint window, int message, nint wParam, nint lParam, ref bool handled)
	{
		if (message != Win32.WmMouseActivate) return 0;

		handled = true;
		return Win32.MaNoActivate;
	}
}

/// <summary>The Delay chip's two layers. See <see cref="Toolbar.Delay"/>.</summary>
internal sealed class DelayFace
{
	/// <summary>Under the icon, filling the chip: where the countdown sweep is drawn.</summary>
	public Grid Sweep { get; } = OverlayWidgets.Plain(new Grid { IsHitTestVisible = false });

	/// <summary>Centred on the chip: the stopwatch for the current delay.</summary>
	public Grid Icon { get; } = OverlayWidgets.Plain(new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
}

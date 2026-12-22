using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// One 24-DIP chip: a Button whose template paints nothing, holding a fill the chip colours itself, a white
/// wash over it for hover and press, and the icon on top -- the in-box tap's <c>Chip()</c>
/// (<c>tap_widgets.h</c>).
/// <para>
/// The colour lives on a Border the chip owns rather than on the Button, so the app's Button style, a theme,
/// or WPF's own visual states have nothing to paint. The wash is set outright rather than animated, because a
/// fade does not settle when the pointer crosses several chips faster than it runs.
/// </para>
/// <para>
/// Not focusable: the toolbar is a window that is never activated, so that a chip's click does not close the
/// app's open menus, and a focusable chip would take keyboard focus into a window that cannot hold it. A chip
/// is still reachable through UI Automation, whose Invoke clicks it.
/// </para>
/// </summary>
internal sealed class ToolbarChip
{
	private readonly Border _fill;
	private readonly Border _glow;
	private readonly Grid _stack;
	private readonly ToolTip _tip;
	private UIElement _content;
	private bool _enabled = true;
	private bool _lit;

	/// <summary>Builds a chip showing <paramref name="content"/>, with <paramref name="tip"/> as its tooltip and automation name.</summary>
	public ToolbarChip(UIElement content, string tip)
	{
		_fill = OverlayWidgets.Plain(new Border { Background = OverlayLook.Idle, CornerRadius = new CornerRadius(3) });
		_glow = OverlayWidgets.Plain(new Border
		{
			Background = OverlayLook.Wash,
			CornerRadius = new CornerRadius(3),
			Opacity = 0,
			IsHitTestVisible = false,
		});

		_content = content;

		// Sized explicitly, because a Button does not stretch its content: the fill would otherwise shrink to the glyph.
		_stack = OverlayWidgets.Plain(new Grid { Width = OverlayLook.ChipSize, Height = OverlayLook.ChipSize });
		_stack.Children.Add(_fill);
		_stack.Children.Add(_glow);
		_stack.Children.Add(content);

		_tip = OverlayWidgets.Plain(new ToolTip { Name = TapSurfaces.TipName });

		Button = new Button
		{
			Content = _stack,
			Width = OverlayLook.ChipSize,
			Height = OverlayLook.ChipSize,
			Padding = new Thickness(0),
			MinWidth = 0,
			MinHeight = 0,
			BorderThickness = new Thickness(0),
			HorizontalContentAlignment = HorizontalAlignment.Stretch,
			VerticalContentAlignment = VerticalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Center,
			Focusable = false,
			Style = ChipStyle.Instance,
		};

		ToolTipService.SetToolTip(Button, _tip);

		// A disabled chip still says what it is and why it is off, which is most of the point of a tooltip on a toolbar that comes before its tools.
		ToolTipService.SetShowOnDisabled(Button, true);
		Tip = tip;

		Button.MouseEnter += (_, _) => _glow.Opacity = OverlayLook.HoverWash;
		Button.MouseLeave += (_, _) => _glow.Opacity = 0;
		Button.PreviewMouseLeftButtonDown += (_, _) => _glow.Opacity = OverlayLook.PressWash;
		Button.PreviewMouseLeftButtonUp += (_, _) => _glow.Opacity = Button.IsMouseOver ? OverlayLook.HoverWash : 0;

		// Losing capture is the case leaving does not cover: press, drag off, release elsewhere.
		Button.LostMouseCapture += (_, _) =>
		{
			if (!Button.IsMouseOver) _glow.Opacity = 0;
		};

		Button.Click += (_, _) => Clicked?.Invoke();
	}

	/// <summary>The Button itself, for placing it in a panel.</summary>
	public Button Button { get; }

	/// <summary>Raised on the UI thread when the chip is clicked, by the pointer or by UI Automation.</summary>
	public event Action? Clicked;

	/// <summary>
	/// The tooltip's text, which is also the chip's automation name unless <see cref="AutomationName"/> says
	/// otherwise. Shown in a TextBlock of the tip's own rather than as bare string content, because WPF draws a
	/// string with a TextBlock it makes itself, which the app's implicit TextBlock style reaches.
	/// </summary>
	public string Tip
	{
		get;
		set
		{
			if (field == value && _tip.Content is not null) return;

			field = value;
			_tip.Content = OverlayWidgets.Plain(new TextBlock { Text = value });
			AutomationProperties.SetName(Button, AutomationName ?? value);
		}
	} = string.Empty;

	/// <summary>A name for screen readers other than the tooltip, as the Delay chip has; null uses the tooltip.</summary>
	public string? AutomationName
	{
		get;
		set
		{
			field = value;
			AutomationProperties.SetName(Button, value ?? Tip);
		}
	}

	/// <summary>Whether the chip shows the accent, which is how a mode, a switch or a waiting press says it is on.</summary>
	public bool Lit
	{
		get => _lit;
		set
		{
			if (_lit == value) return;

			_lit = value;
			_fill.Background = value ? OverlayLook.Accent : OverlayLook.Idle;
		}
	}

	/// <summary>
	/// Whether the chip can be clicked. A disabled chip fades whole -- fill, wash and icon -- and loses its wash,
	/// set beside the state rather than in reply to it: a disabled element gets no leave event, and a chip that
	/// disables itself on the click that operates it would otherwise keep the press wash with the pointer gone.
	/// </summary>
	public bool Enabled
	{
		get => _enabled;
		set
		{
			_enabled = value;
			Button.IsEnabled = value;
			_stack.Opacity = value ? 1.0 : OverlayLook.DisabledFade;
			if (!value) _glow.Opacity = 0;
		}
	}

	/// <summary>The icon on the chip, which a tool may replace: the Delay chip's face changes with the delay.</summary>
	public UIElement Content
	{
		get => _content;
		set
		{
			var index = _stack.Children.IndexOf(_content);
			_stack.Children.RemoveAt(index);
			_stack.Children.Insert(index, value);
			_content = value;
		}
	}

	/// <summary>
	/// The chip's top-left corner on the screen in device pixels, and its size in DIPs, for a tool that puts
	/// something beside it, such as the Delay chip's menu. Null while the chip is not on screen.
	/// </summary>
	public Rect? ScreenBounds()
	{
		if (PresentationSource.FromVisual(Button) is null) return null;

		var origin = Button.PointToScreen(new Point(0, 0));
		return new Rect(origin, new Size(Button.ActualWidth, Button.ActualHeight));
	}

	/// <summary>
	/// The template every chip shares: a ContentPresenter and nothing else, with the default style overridden,
	/// so no state of WPF's own Button template, the app's or a theme's paints anything. The chip's own fill is
	/// the only colour on screen. Built in code, because the tap carries no BAML.
	/// </summary>
	private static class ChipStyle
	{
		public static readonly Style Instance = Build();

		private static Style Build()
		{
			var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
			presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
			presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch);

			var template = new ControlTemplate(typeof(Button)) { VisualTree = presenter };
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

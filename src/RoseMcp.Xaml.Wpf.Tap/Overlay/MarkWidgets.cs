using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The marks drawn over the app on the <see cref="MarksLayer"/>, one for one with the in-box tap's
/// (<c>Outline</c> and <c>Badge</c> in <c>tap_widgets.h</c>): an outline of two contrasting strokes, and a
/// caption badge. Built and handed back rather than attached, because which canvas a mark belongs on is the
/// caller's business. Every piece is <c>IsHitTestVisible = false</c> and isolated from the app's styles.
/// </summary>
internal static class MarkWidgets
{
	/// <summary>How far above an element its badge sits, and the gap between them: the badge's height is taken as this.</summary>
	public const double BadgeHeight = 18.0;

	/// <summary>The gap between a badge and the element it captions.</summary>
	public const double BadgeGap = 2.0;

	/// <summary>The rose every mark is drawn in: RoseMCP's accent.</summary>
	public static readonly SolidColorBrush Rose = OverlayLook.Accent;

	/// <summary>
	/// An outline: an optional rose fill under a dark companion stroke just outside a rose stroke. One stroke
	/// alone vanishes on ground of its own colour, and two contrasting strokes hold on any ground at all. A
	/// <see cref="Grid"/>, so a caller moves one element: the rose stroke fills it, and the dark one is pushed
	/// out by a negative margin so it lands just outside. Collapsed until placed.
	/// </summary>
	/// <param name="thickness">The rose stroke's thickness, which is also how far out the dark one sits.</param>
	/// <param name="dashed">Dashed 3 on 2, as the hover mark is, so it never reads as the pick.</param>
	/// <param name="strokeAlpha">The rose stroke's alpha; the dark one takes the same share of its own.</param>
	/// <param name="fillAlpha">The fill's alpha, or 0 for no fill.</param>
	public static Grid Outline(double thickness, bool dashed, byte strokeAlpha = 0xFF, byte fillAlpha = 0x00)
	{
		var box = OverlayWidgets.Plain(new Grid { Visibility = Visibility.Collapsed, IsHitTestVisible = false });

		if (fillAlpha > 0)
		{
			box.Children.Add(OverlayWidgets.Plain(new Rectangle { Fill = OverlayLook.Brush(fillAlpha, 0xC2, 0x18, 0x5B), IsHitTestVisible = false }));
		}

		var contrast = OverlayWidgets.Plain(new Rectangle
		{
			Stroke = OverlayLook.Brush((byte)(0xB0 * strokeAlpha / 0xFF), 0x10, 0x10, 0x14),
			StrokeThickness = 1,
			Margin = new Thickness(-thickness),
			IsHitTestVisible = false,
		});

		var rose = OverlayWidgets.Plain(new Rectangle
		{
			Stroke = OverlayLook.Brush(strokeAlpha, 0xC2, 0x18, 0x5B),
			StrokeThickness = thickness,
			IsHitTestVisible = false,
		});

		if (dashed)
		{
			contrast.StrokeDashArray = Dashes();
			rose.StrokeDashArray = Dashes();
		}

		box.Children.Add(contrast);
		box.Children.Add(rose);
		return box;
	}

	/// <summary>A caption badge: light text on the rose, with a dark edge. Collapsed until placed; set its text with <see cref="SetCaption"/>.</summary>
	public static Border Badge() => OverlayWidgets.Plain(new Border
	{
		Visibility = Visibility.Collapsed,
		IsHitTestVisible = false,
		Background = Rose,
		BorderBrush = OverlayLook.Brush(0x90, 0x10, 0x10, 0x14),
		BorderThickness = new Thickness(1),
		CornerRadius = new CornerRadius(2),
		Padding = new Thickness(4, 1, 4, 2),
		Child = OverlayWidgets.Plain(new TextBlock
		{
			FontSize = 11.0,
			Foreground = OverlayLook.Grey(0xF0),
			FontFamily = OverlayLook.TextFont,
			IsHitTestVisible = false,
		}),
	});

	/// <summary>Sets what a badge from <see cref="Badge"/> says.</summary>
	public static void SetCaption(Border badge, string caption)
	{
		if (badge.Child is TextBlock text) text.Text = caption;
	}

	/// <summary>
	/// Puts <paramref name="box"/> over <paramref name="bounds"/> and <paramref name="badge"/> above it saying
	/// <paramref name="caption"/>, or inside its top edge where above would be off the top of the window; or
	/// hides both when <paramref name="bounds"/> is null.
	/// </summary>
	public static void Place(Grid box, Border badge, Rect? bounds, string caption)
	{
		if (bounds is not { } rect || rect.IsEmpty)
		{
			box.Visibility = Visibility.Collapsed;
			badge.Visibility = Visibility.Collapsed;
			return;
		}

		box.Width = rect.Width;
		box.Height = rect.Height;
		Canvas.SetLeft(box, rect.X);
		Canvas.SetTop(box, rect.Y);
		box.Visibility = Visibility.Visible;

		SetCaption(badge, caption);
		var top = rect.Y - BadgeHeight - BadgeGap;
		Canvas.SetLeft(badge, rect.X);
		Canvas.SetTop(badge, top < 0.0 ? rect.Y + 2.0 : top);
		badge.Visibility = Visibility.Visible;
	}

	/// <summary>
	/// What a badge says about an element: its short type name, or <c>Type · Name</c> when it is named. The dot is
	/// U+00B7 with a space each side, as the in-box tap writes it.
	/// </summary>
	public static string Describe(DependencyObject element)
	{
		var type = element.GetType().Name;
		var name = TapVisualTree.NameOf(element);
		return name.Length == 0 ? type : type + " \u00B7 " + name;
	}

	private static DoubleCollection Dashes()
	{
		var dashes = new DoubleCollection { 3, 2 };
		dashes.Freeze();
		return dashes;
	}
}

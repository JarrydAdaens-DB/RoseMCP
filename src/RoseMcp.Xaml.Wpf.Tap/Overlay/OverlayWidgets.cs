using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace RoseMcp.Xaml.Wpf.Tap.Overlay;

/// <summary>
/// The pieces the toolbar is built from, one for one with the in-box tap's widget kit
/// (<c>tap_widgets.h</c>): glyphs, the grip's dots, the drawn icons and the rose mark. Every element is built
/// in code and isolated from the app's styles by <see cref="Plain{T}"/>.
/// </summary>
internal static class OverlayWidgets
{
	public const char IconPointer = '\uE8B0';
	public const char IconHide = '\uE76B';
	public const char IconMyXaml = '\uE943';
	public const char IconDeselect = '\uE711';
	public const char IconZoom = '\uE71E';
	public const char IconZoomIn = '\uE8A3';
	public const char IconZoomOut = '\uE71F';
	public const char IconPixels = '\uE7A8';
	public const char IconScale = '\uE740';
	public const char IconRulers = '\uECC6';
	public const char IconTimer = '\uE916';

	/// <summary>
	/// Gives <paramref name="element"/> an explicit, empty style of its own type, so an implicit style the app
	/// declares for that type in its resources does not reach it. The toolbar is in the app's process, and an
	/// app's implicit styles reach every element of the type in every window the process shows, the tap's
	/// included. A style set on the element is what stops that lookup.
	/// </summary>
	public static T Plain<T>(T element)
		where T : FrameworkElement
	{
		element.Style = new Style(element.GetType());
		return element;
	}

	/// <summary>A centred line of text in one grey. <paramref name="fontFamily"/> null draws it in the toolbar's own font.</summary>
	public static TextBlock Label(string text, double size, byte grey, FontFamily? fontFamily = null)
	{
		var block = Plain(new TextBlock
		{
			Text = text,
			FontSize = size,
			Foreground = OverlayLook.Grey(grey),
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
		});

		if (fontFamily is not null) block.FontFamily = fontFamily;
		return block;
	}

	/// <summary>One icon from Segoe MDL2 Assets, in the chips' ink.</summary>
	public static TextBlock Glyph(char glyph, double size) => Label(glyph.ToString(), size, 0xDC, OverlayLook.IconFont);

	/// <summary>
	/// Six dots, in two columns of three, drawn rather than typed: the characters that look like a grip are
	/// missing from Segoe UI on some machines, and a missing glyph is a hollow box. The grip draws them in
	/// <c>0x8C</c>, the thumb in <c>0xB8</c>.
	/// </summary>
	public static UIElement Dots(byte grey)
	{
		var brush = OverlayLook.Grey(grey);
		var columns = Plain(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center });

		for (var column = 0; column < 2; column++)
		{
			var rows = Plain(new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(column == 0 ? 0 : 2, 0, 0, 0) });
			for (var row = 0; row < 3; row++)
			{
				rows.Children.Add(Plain(new Ellipse { Width = 2, Height = 2, Fill = brush, Margin = new Thickness(0, row == 0 ? 0 : 2, 0, 0) }));
			}

			columns.Children.Add(rows);
		}

		return columns;
	}

	/// <summary>A pointer inside a dashed marquee: Select. MDL2 has no single glyph for it that stays legible at chip size.</summary>
	public static UIElement SelectIcon()
	{
		var host = Plain(new Grid { Width = 16, Height = 16 });
		host.Children.Add(Plain(new Rectangle
		{
			Stroke = OverlayLook.Ink,
			StrokeThickness = 1,
			StrokeDashArray = [2, 2],
			Width = 13,
			Height = 13,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
		}));

		var pointer = Glyph(IconPointer, 10);
		pointer.Margin = new Thickness(4, 3, 0, 0);
		host.Children.Add(pointer);
		return host;
	}

	/// <summary>A dashed box with a dot on its corner: an element marked as changed, drawn the way the marks over the app are.</summary>
	public static UIElement ChangesIcon()
	{
		var host = Plain(new Grid { Width = 16, Height = 16 });
		host.Children.Add(Plain(new Rectangle
		{
			Stroke = OverlayLook.Ink,
			StrokeThickness = 1,
			StrokeDashArray = [2, 1.5],
			Width = 11,
			Height = 11,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(1, 0, 0, 1),
		}));

		host.Children.Add(Plain(new Ellipse
		{
			Fill = OverlayLook.Ink,
			Width = 5,
			Height = 5,
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(0, 1, 1, 0),
		}));

		return host;
	}

	/// <summary>A speech bubble with its tail at the lower left: Ask. Shapes, because the chat glyphs differ between icon fonts.</summary>
	public static UIElement AskIcon()
	{
		var host = Plain(new Grid { Width = 16, Height = 16 });
		host.Children.Add(Plain(new Rectangle
		{
			Stroke = OverlayLook.Ink,
			StrokeThickness = 1.2,
			RadiusX = 1.5,
			RadiusY = 1.5,
			Width = 13,
			Height = 9,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(0, 2, 0, 0),
		}));

		host.Children.Add(Plain(new Polyline
		{
			Stroke = OverlayLook.Ink,
			StrokeThickness = 1.2,
			StrokeLineJoin = PenLineJoin.Round,
			Points = [new Point(4.5, 10.5), new Point(4.5, 14), new Point(8, 10.5)],
		}));

		return host;
	}

	/// <summary>
	/// The stopwatch the Delay chip shows: slashed for no delay, or with the number of seconds in a badge at its
	/// lower right. A new element per call, because no delay and a delay are different compositions.
	/// </summary>
	public static Grid DelayIcon(int seconds)
	{
		var host = Plain(new Grid { Width = 16, Height = 16 });

		var watch = Glyph(IconTimer, 13);
		watch.HorizontalAlignment = HorizontalAlignment.Left;
		watch.VerticalAlignment = VerticalAlignment.Top;
		host.Children.Add(watch);

		if (seconds <= 0)
		{
			// A dark stroke under the light one, so the slash reads over the glyph it crosses.
			host.Children.Add(Plain(new Line { X1 = 2, Y1 = 2, X2 = 14, Y2 = 14, StrokeThickness = 3.0, Stroke = OverlayLook.Grey(0x1C) }));
			host.Children.Add(Plain(new Line { X1 = 2, Y1 = 2, X2 = 14, Y2 = 14, StrokeThickness = 1.5, Stroke = OverlayLook.Ink }));
			return host;
		}

		var digit = Label(seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), 8, 0xF4);
		digit.FontWeight = FontWeights.Bold;
		host.Children.Add(Plain(new Border
		{
			Background = OverlayLook.Brush(0xFF, 0x1C, 0x1C, 0x22),
			CornerRadius = new CornerRadius(2),
			Padding = new Thickness(1, 0, 1, 0),
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(0, 0, -3, -2),
			Child = digit,
		}));

		return host;
	}

	/// <summary>
	/// The mark: the rhodonea rose r = cos(3θ/2) of the app icon (<c>tools/Rose.ps1</c>), rotated a quarter turn
	/// and filled even-odd, which is what makes the six petals: the fill cancels where the curve crosses
	/// itself. Drawn as geometry, so it is exact at any size and DPI and needs no resource.
	/// </summary>
	public static UIElement RoseMark()
	{
		const double Extent = 16.0;
		const double Centre = Extent / 2.0;
		const double Radius = Extent * 0.46;
		const double Rotation = Math.PI / 2.0;
		const double K = 3.0 / 2.0;
		const double End = 4.0 * Math.PI;
		const int Steps = 720;

		var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
		using (var context = geometry.Open())
		{
			var points = new List<Point>(Steps);
			var start = default(Point);
			for (var i = 0; i <= Steps; i++)
			{
				var t = End * i / Steps;
				var r = Radius * Math.Cos(K * t);
				var point = new Point(Centre + (r * Math.Cos(t + Rotation)), Centre + (r * Math.Sin(t + Rotation)));
				if (i == 0)
				{
					start = point;
				}
				else
				{
					points.Add(point);
				}
			}

			context.BeginFigure(start, isFilled: true, isClosed: true);
			context.PolyLineTo(points, isStroked: true, isSmoothJoin: false);
		}

		geometry.Freeze();

		return Plain(new System.Windows.Shapes.Path
		{
			Data = geometry,
			Fill = OverlayLook.Mark,
			Width = Extent,
			Height = Extent,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(2, 0, 3, 0),
		});
	}
}

/// <summary>
/// One element's opacity, faded to a target over <see cref="OverlayLook.FadeTime"/> with no starting value, so
/// a fade that is interrupted hands over from wherever it had reached rather than jumping. Asking for the
/// target it already has does nothing, so a caller may ask on every pointer move.
/// </summary>
internal sealed class Fader(UIElement element)
{
	private double? _target;

	/// <summary>Fades to <paramref name="opacity"/>, unless that is already where it is going.</summary>
	public void To(double opacity)
	{
		if (_target == opacity) return;

		_target = opacity;
		element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(opacity, OverlayLook.FadeTime), HandoffBehavior.SnapshotAndReplace);
	}

	/// <summary>Goes to <paramref name="opacity"/> at once, dropping any fade under way.</summary>
	public void Snap(double opacity)
	{
		_target = opacity;
		element.BeginAnimation(UIElement.OpacityProperty, null);
		element.Opacity = opacity;
	}
}

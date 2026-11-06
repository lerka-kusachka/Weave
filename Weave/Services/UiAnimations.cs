using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Weave.Services;

/// Небольшие плавные анимации интерфейса. Все короткие (0,15-0,2 с), чтобы быть приятными, но не заметными.
public static class UiAnimations
{
    private static readonly IEasingFunction EaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };

    /// Мягкое появление выпадающего списка: проявление и лёгкий сдвиг вниз.
    public static void DropIn(FrameworkElement card)
    {
        if (card.RenderTransform is not TranslateTransform shift || shift.IsFrozen)
        {
            shift = new TranslateTransform();
            card.RenderTransform = shift;
        }

        card.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOut });
        shift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(190)) { EasingFunction = EaseOut });
    }

    /// Плавный поворот стрелки-шеврона.
    public static void Rotate(RotateTransform transform, double angle)
    {
        transform.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(angle, TimeSpan.FromMilliseconds(170)) { EasingFunction = EaseOut });
    }

    public static void AnimateBackground(Border border, Color to, int ms = 160) =>
        border.Background = Animate(border.Background, to, ms);

    public static void AnimateFill(Shape shape, Color to, int ms = 160) =>
        shape.Fill = Animate(shape.Fill, to, ms);

    public static void AnimateForeground(TextBlock text, Color to, int ms = 160) =>
        text.Foreground = Animate(text.Foreground, to, ms);

    // Замороженные кисти (Brushes.Transparent и т. п.) анимировать нельзя, поэтому берём свою копию.
    // Анимация идёт от текущего цвета к целевому, поэтому быстрые наведения не дёргаются.
    private static Brush Animate(Brush? current, Color to, int ms)
    {
        var brush = current as SolidColorBrush;
        var transparentTarget = Color.FromArgb(0, to.R, to.G, to.B); // из прозрачного плавно, без белой вспышки

        if (brush == null || brush.IsFrozen)
        {
            var start = brush?.Color ?? transparentTarget;
            if (start.A == 0) start = transparentTarget;
            brush = new SolidColorBrush(start);
        }
        else if (brush.Color.A == 0)
        {
            brush.Color = transparentTarget;
        }

        brush.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = EaseOut });
        return brush;
    }
}

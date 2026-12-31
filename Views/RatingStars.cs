using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GHPC_Mod_Manager.Views;

/// <summary>按均分比例绘制五颗星；可编辑时支持半星预览与键盘选择。</summary>
public sealed class RatingStars : Control
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(decimal?),
        typeof(RatingStars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
            (sender, _) => ((RatingStars)sender).UpdatePreview(null)));
    public static readonly DependencyProperty StarProperty = DependencyProperty.Register(nameof(Star), typeof(Geometry),
        typeof(RatingStars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyPropertyKey PreviewPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Preview),
        typeof(decimal?), typeof(RatingStars), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PreviewProperty = PreviewPropertyKey.DependencyProperty;

    public decimal? Value { get => (decimal?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public decimal? Preview => (decimal?)GetValue(PreviewProperty);
    public Geometry? Star { get => (Geometry?)GetValue(StarProperty); set => SetValue(StarProperty, value); }

    public RatingStars()
    {
        IsEnabledChanged += (_, _) => UpdatePreview(null);
    }

    private void UpdatePreview(decimal? score) => SetValue(PreviewPropertyKey, score ?? Value);

    protected override void OnRender(DrawingContext dc)
    {
        if (Star == null || ActualWidth <= 0 || ActualHeight <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var slot = ActualWidth / 5;
        var bounds = Star.Bounds;
        var scale = Math.Min(slot * 0.9 / bounds.Width, ActualHeight / bounds.Height);
        var score = (double)(Preview ?? 0m);
        for (int i = 0; i < 5; i++)
        {
            double x = i * slot + (slot - bounds.Width * scale) / 2 - bounds.X * scale;
            double y = (ActualHeight - bounds.Height * scale) / 2 - bounds.Y * scale;
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x, y));
            double fill = Math.Clamp(score - i, 0, 1);
            if (fill < 1)
            {
                dc.PushOpacity(0.25);
                dc.DrawGeometry(Background, null, Star);
                dc.Pop();
            }
            if (fill > 0)
            {
                if (fill < 1) dc.PushClip(new RectangleGeometry(new Rect(bounds.X, bounds.Y, bounds.Width * fill, bounds.Height)));
                dc.DrawGeometry(Foreground, null, Star);
                if (fill < 1) dc.Pop();
            }
            dc.Pop();
        }
    }

    internal static decimal ScoreAt(double x, double width) => Math.Clamp((int)(x / width * 10), 0, 9) * 0.5m + 0.5m;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Focusable) UpdatePreview(ScoreAt(e.GetPosition(this).X, ActualWidth));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        UpdatePreview(null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!Focusable) return;
        Focus();
        SetCurrentValue(ValueProperty, ScoreAt(e.GetPosition(this).X, ActualWidth));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Focusable) return;
        decimal? score = e.Key switch
        {
            Key.Left or Key.Down => Math.Max(0m, (Value ?? 0m) - 0.5m),
            Key.Right or Key.Up => Math.Min(5m, (Value ?? 0m) + 0.5m),
            Key.Home or Key.D0 or Key.NumPad0 => 0m,
            Key.End => 5m,
            _ => null
        };
        if (score == null) return;
        SetCurrentValue(ValueProperty, score);
        UpdatePreview(null);
        e.Handled = true;
    }
}

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LivelyCraft.Controls;

/// <summary>用皮肤贴图拼装一个 2D 角色预览（正/背面），不依赖任何 3D 库。</summary>
public sealed class SkinPreview : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(SkinPreview),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 1 || h <= 1) return;

        // 角色高 33 单位（头顶空 1 格 + 头 8 + 身 12 + 腿 12），按 33 取格子大小，避免脚被裁掉。
        var unit = Math.Min(w / 16.0, h / 33.0);
        var ox = (w - unit * 16) / 2;
        var oy = (h - unit * 33) / 2;

        if (Source is not BitmapSource bmp)
        {
            // 未选中皮肤时画个空框；用 TryFindResource，控件不在可视树上时也不会抛异常。
            var brush = TryFindResource("LineBrush") as Brush ?? Brushes.Gray;
            var pen = new Pen(brush, 1);
            dc.DrawRoundedRectangle(null, pen, new Rect(w / 2 - unit * 5, h / 2 - unit * 10, unit * 10, unit * 20), 6, 6);
            return;
        }

        // 头
        Part(dc, bmp, 8, 8, 8, 8, ox + 4 * unit, oy + 1 * unit, 8 * unit, 8 * unit);
        // 身体
        Part(dc, bmp, 20, 20, 8, 12, ox + 4 * unit, oy + 9 * unit, 8 * unit, 12 * unit);
        // 右臂
        Part(dc, bmp, 44, 20, 4, 12, ox + 0 * unit, oy + 9 * unit, 4 * unit, 12 * unit);
        // 左臂
        Part(dc, bmp, 36, 52, 4, 12, ox + 12 * unit, oy + 9 * unit, 4 * unit, 12 * unit);
        // 右腿
        Part(dc, bmp, 4, 20, 4, 12, ox + 4 * unit, oy + 21 * unit, 4 * unit, 12 * unit);
        // 左腿
        Part(dc, bmp, 20, 52, 4, 12, ox + 8 * unit, oy + 21 * unit, 4 * unit, 12 * unit);
    }

    private static void Part(DrawingContext dc, BitmapSource bmp, int sx, int sy, int sw, int sh,
        double dx, double dy, double dw, double dh)
    {
        var scaleX = dw / sw;
        var scaleY = dh / sh;
        var full = new Rect(dx - sx * scaleX, dy - sy * scaleY, bmp.PixelWidth * scaleX, bmp.PixelHeight * scaleY);
        dc.PushClip(new RectangleGeometry(new Rect(dx, dy, dw, dh)));
        // 贴图由 PageImages 加载后 Freeze()，不能再设置缩放模式；
        // 像素风缩放由 XAML 上的 RenderOptions.BitmapScalingMode 控制。
        dc.DrawImage(bmp, full);
        dc.Pop();
    }
}

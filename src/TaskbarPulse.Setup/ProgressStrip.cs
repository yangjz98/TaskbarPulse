using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TaskbarPulse.Setup;

/// <summary>
/// 自己画的进度条。
///
/// 用 WinForms 自带 ProgressBar 也能跑，但它的配色跟着系统主题走（浅色下是绿的、
/// 深色下还没法改成我们要的蓝），和整个向导的深色底不搭；再加上要显示百分比数字，
/// 干脆自己画 —— 一条 6px 高、圆头、带强调色的细条。
/// </summary>
internal sealed class ProgressStrip : Control
{
    private int _value;
    private string _caption = string.Empty;

    public ProgressStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 26;
        BackColor = Color.FromArgb(0x1F, 0x1F, 0x1F);
    }

    /// <summary>0~100。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (clamped == _value)
            {
                return;
            }

            _value = clamped;
            Invalidate();
        }
    }

    /// <summary>右侧的百分比文字（比如 "43%"）。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Caption
    {
        get => _caption;
        set
        {
            if (_caption == value)
            {
                return;
            }

            _caption = value ?? string.Empty;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        const int barHeight = 6;
        const int textWidth = 44;
        var barWidth = Math.Max(40, Width - textWidth - 8);
        var top = 8;

        using (var track = new SolidBrush(Color.FromArgb(0x3A, 0x3A, 0x3A)))
        {
            FillRounded(graphics, track, new Rectangle(0, top, barWidth, barHeight));
        }

        var filled = (int)Math.Round(barWidth * (_value / 100.0));
        if (filled > 0)
        {
            using var accent = new SolidBrush(Color.FromArgb(0x4C, 0xC2, 0xFF));
            FillRounded(graphics, accent, new Rectangle(0, top, Math.Max(barHeight, filled), barHeight));
        }

        TextRenderer.DrawText(
            graphics,
            $"{_value}%",
            new Font("Consolas", 8.5F),
            new Rectangle(barWidth + 8, top - 6, textWidth, 18),
            Color.FromArgb(0xBB, 0xBB, 0xBB),
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private static void FillRounded(Graphics graphics, Brush brush, Rectangle rect)
    {
        using var path = new GraphicsPath();
        var radius = rect.Height;
        path.AddArc(rect.X, rect.Y, radius, radius, 90, 180);
        path.AddArc(rect.Right - radius, rect.Y, radius, radius, 270, 180);
        path.CloseFigure();
        graphics.FillPath(brush, path);
    }
}

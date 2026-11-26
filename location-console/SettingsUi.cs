using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LocationConsole
{
    internal enum ToolIcon { None, Pin, Locate, Refresh, Settings, Plus, Minus }
    internal enum ButtonTone { Neutral, Tinted, Primary }

    internal static class SettingsUi
    {
        internal static readonly bool HighContrast = SystemInformation.HighContrast;
        internal static readonly Color Canvas = HighContrast ? SystemColors.Window : Color.FromArgb(242, 242, 247);
        internal static readonly Color Surface = HighContrast ? SystemColors.Window : Color.White;
        internal static readonly Color Well = HighContrast ? SystemColors.Window : Color.FromArgb(242, 243, 247);
        internal static readonly Color Ink = HighContrast ? SystemColors.WindowText : Color.FromArgb(29, 29, 35);
        internal static readonly Color Muted = HighContrast ? Ink : Color.FromArgb(79, 82, 94);
        internal static readonly Color DisabledInk = HighContrast ? SystemColors.GrayText : Color.FromArgb(128, 130, 142);
        internal static readonly Color Rule = HighContrast ? Ink : Color.FromArgb(219, 221, 230);
        internal static readonly Color Blue = HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 90, 200);
        internal static readonly Color Tint = HighContrast ? Surface : Color.FromArgb(232, 241, 255);
        internal static readonly Color Warning = HighContrast ? Surface : Color.FromArgb(255, 239, 216);
        internal static readonly Color WarningInk = HighContrast ? Ink : Color.FromArgb(117, 65, 17);
        internal static readonly Color ErrorInk = HighContrast ? Ink : Color.FromArgb(157, 37, 49);

        internal static Font TextFont(float size = 10, FontStyle style = FontStyle.Regular)
        {
            return new Font("Microsoft YaHei UI", size, style);
        }

        internal static Font NumberFont(float size, FontStyle style = FontStyle.Regular)
        {
            return new Font("Segoe UI", size, style);
        }

        internal static Label Label(string text, Color color, Font font = null)
        {
            var label = new Label { Text = text, ForeColor = color, Dock = DockStyle.Fill, Margin = new Padding(0),
                TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            if (font != null) label.Font = font;
            return label;
        }

        internal static TableLayoutPanel Grid(int columns, int rows)
        {
            return new TableLayoutPanel { ColumnCount = columns, RowCount = rows, Margin = new Padding(0), Dock = DockStyle.Fill,
                GrowStyle = TableLayoutPanelGrowStyle.FixedSize };
        }

        internal static FlowLayoutPanel Commands(params Control[] controls)
        {
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            flow.Controls.AddRange(controls);
            return flow;
        }

        internal static SettingsButton Button(string text, ButtonTone tone = ButtonTone.Neutral, ToolIcon icon = ToolIcon.None, bool iconOnly = false)
        {
            return new SettingsButton(text, tone, icon, iconOnly);
        }

        internal static SettingsPanel Card(Padding padding)
        {
            return new SettingsPanel(Surface, Rule) { Padding = padding };
        }

        internal static Control Section(string title, Control contents)
        {
            var section = Grid(1, 2);
            section.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            section.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var heading = Label(title, Ink, TextFont(11, FontStyle.Bold));
            heading.Margin = new Padding(2, 0, 0, 3);
            section.Controls.Add(heading, 0, 0);
            section.Controls.Add(contents, 0, 1);
            return section;
        }

        internal static TextBox Input(string name)
        {
            return new TextBox { AccessibleName = name, BorderStyle = BorderStyle.None, Margin = new Padding(0),
                Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Well, ForeColor = Ink, Font = NumberFont(12) };
        }

        internal static Control Field(TextBox input)
        {
            var frame = new SettingsPanel(Well, Rule) { Padding = new Padding(11, 0, 11, 0) };
            var interior = Grid(1, 1);
            interior.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            interior.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            interior.Controls.Add(input, 0, 0);
            frame.Controls.Add(interior);
            frame.TrackFocus(input);
            return frame;
        }

        internal static int Pixels(int value, Control control)
        {
            Form form = control.FindForm();
            float dpi = form == null ? control.DeviceDpi : form.CurrentAutoScaleDimensions.Width;
            return (int)Math.Round(value * dpi / 96.0);
        }

        internal static GraphicsPath Rounded(RectangleF bounds, int radius)
        {
            var path = new GraphicsPath();
            float corner = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            path.AddArc(bounds.Left, bounds.Top, corner, corner, 180, 90);
            path.AddArc(bounds.Right - corner, bounds.Top, corner, corner, 270, 90);
            path.AddArc(bounds.Right - corner, bounds.Bottom - corner, corner, corner, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - corner, corner, corner, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void DrawShape(Graphics g, RectangleF bounds, int radius, Color fill, Color stroke, float width)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            var oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var shape = Rounded(bounds, radius))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(stroke, width))
            {
                g.FillPath(brush, shape);
                if (stroke.A != 0) g.DrawPath(pen, shape);
            }
            g.SmoothingMode = oldMode;
        }

        // Lucide geometry in its original 24-unit viewbox (see LUCIDE-LICENSE.txt).
        internal static void DrawIcon(Graphics g, Rectangle bounds, ToolIcon icon, Color color)
        {
            var state = g.Save();
            g.TranslateTransform(bounds.X, bounds.Y);
            g.ScaleTransform(bounds.Width / 24f, bounds.Height / 24f);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(color, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (icon)
                {
                    case ToolIcon.Pin:
                        using (var pin = new GraphicsPath())
                        {
                            pin.AddBezier(20, 10, 20, 14.99f, 14.46f, 20.19f, 12.6f, 21.8f);
                            pin.AddBezier(12.6f, 21.8f, 12.26f, 22.07f, 11.74f, 22.07f, 11.4f, 21.8f);
                            pin.AddBezier(11.4f, 21.8f, 9.54f, 20.19f, 4, 14.99f, 4, 10);
                            pin.AddArc(4, 2, 16, 16, 180, 180);
                            pin.CloseFigure();
                            g.DrawPath(pen, pin);
                        }
                        g.DrawEllipse(pen, 9, 7, 6, 6);
                        break;
                    case ToolIcon.Locate:
                        g.DrawEllipse(pen, 5, 5, 14, 14);
                        g.DrawEllipse(pen, 9, 9, 6, 6);
                        g.DrawLine(pen, 2, 12, 5, 12); g.DrawLine(pen, 19, 12, 22, 12);
                        g.DrawLine(pen, 12, 2, 12, 5); g.DrawLine(pen, 12, 19, 12, 22);
                        break;
                    case ToolIcon.Refresh:
                        g.DrawArc(pen, 3, 3, 18, 18, 180, 135);
                        g.DrawArc(pen, 3, 3, 18, 18, 0, 135);
                        g.DrawLine(pen, 18.36f, 5.64f, 21, 8);
                        g.DrawLine(pen, 5.64f, 18.36f, 3, 16);
                        g.DrawLines(pen, new[] { new Point(21, 3), new Point(21, 8), new Point(16, 8) });
                        g.DrawLines(pen, new[] { new Point(3, 21), new Point(3, 16), new Point(8, 16) });
                        break;
                    case ToolIcon.Settings:
                        g.DrawLine(pen, 10, 7, 19, 7); g.DrawLine(pen, 5, 17, 14, 17);
                        g.DrawEllipse(pen, 4, 4, 6, 6); g.DrawEllipse(pen, 14, 14, 6, 6);
                        break;
                    case ToolIcon.Plus:
                        g.DrawLine(pen, 12, 5, 12, 19);
                        goto case ToolIcon.Minus;
                    case ToolIcon.Minus:
                        g.DrawLine(pen, 5, 12, 19, 12);
                        break;
                }
            }
            g.Restore(state);
        }
    }

    internal sealed class SettingsPanel : Panel
    {
        internal Color Fill { get; set; }
        private readonly Color stroke;
        private Control focusTarget;

        internal SettingsPanel(Color fill, Color stroke)
        {
            Fill = fill;
            this.stroke = stroke;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
            Dock = DockStyle.Fill;
            Margin = new Padding(0);
            TabStop = false;
        }

        internal void TrackFocus(Control control)
        {
            focusTarget = control;
            control.GotFocus += (s, e) => Invalidate();
            control.LostFocus += (s, e) => Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            bool focused = focusTarget != null && focusTarget.Focused;
            int line = SettingsUi.Pixels(focused ? 2 : 1, this);
            SettingsUi.DrawShape(e.Graphics, new RectangleF(line / 2f, line / 2f, Width - line, Height - line),
                SettingsUi.Pixels(8, this), Fill, focused ? SettingsUi.Blue : stroke, line);
        }
    }

    internal sealed class SettingsButton : Button
    {
        private readonly ButtonTone tone;
        private readonly ToolIcon icon;
        private readonly bool iconOnly;
        private bool hovered, pressed;
        private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        internal SettingsButton(string text, ButtonTone tone, ToolIcon icon, bool iconOnly)
        {
            this.tone = tone;
            this.icon = icon;
            this.iconOnly = iconOnly;
            SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Text = AccessibleName = text;
            FlatStyle = FlatStyle.Flat;
            // ButtonBase skips background painting by default, leaving the rounded corners unpainted.
            SetStyle(ControlStyles.Opaque, false);
            UseVisualStyleBackColor = false;
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            AutoSize = true;
            Margin = new Padding(0, 0, 8, 0);
            MinimumSize = new Size(iconOnly ? 44 : 72, 44);
        }

        private int Px(int value) { return SettingsUi.Pixels(value, this); }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var text = iconOnly ? Size.Empty : TextRenderer.MeasureText(Text, Font, Size.Empty, TextFlags);
            int width = iconOnly ? Px(44) : text.Width + Px(icon == ToolIcon.None ? 24 : 50);
            return new Size(Math.Max(width, MinimumSize.Width), Math.Max(text.Height + Px(16), MinimumSize.Height));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool primary = tone == ButtonTone.Primary;
            bool tinted = tone == ButtonTone.Tinted;
            Color fill = !Enabled ? SettingsUi.Well : primary ? SettingsUi.Blue : tinted ? SettingsUi.Tint : SettingsUi.Well;
            Color ink = !Enabled ? SettingsUi.DisabledInk :
                primary ? (SettingsUi.HighContrast ? SystemColors.HighlightText : Color.White) : tinted ? SettingsUi.Blue : SettingsUi.Ink;
            if (Enabled && (pressed || hovered) && !SettingsUi.HighContrast)
                fill = ControlPaint.Dark(fill, pressed ? 0.10f : 0.04f);
            Color edge = SettingsUi.HighContrast ? SettingsUi.Ink : Color.Transparent;
            int line = Px(1), inset = Px(1);
            SettingsUi.DrawShape(e.Graphics, new RectangleF(inset + line / 2f, inset + line / 2f,
                Width - 2 * inset - line, Height - 2 * inset - line), Px(8), fill, edge, line);
            if (Focused)
            {
                int focus = Px(3);
                SettingsUi.DrawShape(e.Graphics, new RectangleF(focus, focus, Width - 2 * focus, Height - 2 * focus),
                    Px(6), Color.Transparent, ink == Color.White || primary ? ink : SettingsUi.Blue, Px(2));
            }

            Size text = iconOnly ? Size.Empty : TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, TextFlags);
            int image = icon == ToolIcon.None ? 0 : Px(18);
            int gap = image > 0 && !iconOnly ? Px(7) : 0;
            int x = (Width - text.Width - image - gap) / 2;
            if (image > 0) SettingsUi.DrawIcon(e.Graphics, new Rectangle(x, (Height - image) / 2, image, image), icon, ink);
            if (!iconOnly) TextRenderer.DrawText(e.Graphics, Text, Font,
                new Rectangle(x + image + gap, 0, text.Width, Height), ink, TextFlags | TextFormatFlags.VerticalCenter);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); pressed = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }
}

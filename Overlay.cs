using System.Drawing.Drawing2D;

namespace WalkieTalkie;

/// <summary>
/// Small always-on-top pill in the bottom-right corner showing who is talking.
/// Never steals focus and is click-through.
/// </summary>
sealed class Overlay : Form
{
    readonly Label label;
    readonly Panel dot;

    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(28, 28, 30);
        Opacity = 0.94;

        dot = new Panel();
        label = new Label
        {
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = false,
            BackColor = Color.Transparent,
        };
        Controls.Add(dot);
        Controls.Add(label);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            return cp;
        }
    }

    string lastText = "";
    Color lastColor;

    public void ShowMessage(string text, Color accent)
    {
        if (Visible && text == lastText && accent == lastColor) return;
        lastText = text;
        lastColor = accent;

        float s = DeviceDpi / 96f;
        int h = (int)(46 * s);
        int pad = (int)(16 * s);
        int dotSize = (int)(12 * s);
        int textW = TextRenderer.MeasureText(text, label.Font).Width;
        int w = Math.Max((int)(200 * s), pad + dotSize + (int)(12 * s) + textW + pad);

        Size = new Size(w, h);
        dot.SetBounds(pad, (h - dotSize) / 2, dotSize, dotSize);
        dot.BackColor = accent;
        dot.Region = Ellipse(dotSize);
        label.SetBounds(pad + dotSize + (int)(10 * s), 0, w - pad - dotSize - (int)(10 * s) - pad / 2, h);
        label.Text = text;
        Region = Rounded(w, h, h / 2);

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(wa.Right - w - pad, wa.Bottom - h - pad);
        if (!Visible) Show();
    }

    public void HideMessage()
    {
        if (Visible) Hide();
    }

    static Region Ellipse(int d)
    {
        using var p = new GraphicsPath();
        p.AddEllipse(0, 0, d, d);
        return new Region(p);
    }

    static Region Rounded(int w, int h, int r)
    {
        using var p = new GraphicsPath();
        int d = r * 2;
        p.AddArc(0, 0, d, d, 180, 90);
        p.AddArc(w - d, 0, d, d, 270, 90);
        p.AddArc(w - d, h - d, d, d, 0, 90);
        p.AddArc(0, h - d, d, d, 90, 90);
        p.CloseFigure();
        return new Region(p);
    }
}

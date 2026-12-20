using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Voidsweep.Core;

namespace Voidsweep.App;

public static class Theme
{
    public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    public static SolidColorBrush B(Color c, double opacity = 1) { var b = new SolidColorBrush(c) { Opacity = opacity }; b.Freeze(); return b; }
    public static readonly Color Ion = C("#43E5FF"), Plasma = C("#FF4FA3"), Solar = C("#FFC052"), Violet = C("#8F73FF"), Seam = C("#3D3285"), HullUp = C("#251C5C"), Abyss = C("#0E0A2B"), Ink = C("#F0EDFF"), Dim = C("#ADA4DE");
    public static readonly Typeface Face = new(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static readonly Typeface Light = new(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.Light, FontStretches.Normal);
    static readonly Color[] Kinds = [C("#43C8FF"), C("#FF7AC0"), C("#5CF0B8"), C("#FFC052"), C("#8F73FF"), C("#E4E86A"), C("#8C86B8")];
    public static Color Of(FileKind k) => Kinds[(int)k];
    public static string NameOf(FileKind k) => k.ToString();
    public static Pen Pen(Color c, double w, double opacity = 1) { var p = new Pen(B(c, opacity), w) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat }; p.Freeze(); return p; }

    public static Geometry Cut(Rect r, double cut)
    {
        cut = Math.Min(cut, Math.Min(r.Width, r.Height) / 2);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new(r.Left + cut, r.Top), true, true);
            c.PolyLineTo([new(r.Right, r.Top), new(r.Right, r.Bottom - cut), new(r.Right - cut, r.Bottom), new(r.Left, r.Bottom), new(r.Left, r.Top + cut)], true, false);
        }
        g.Freeze(); return g;
    }
}

/// <summary>A panel with two opposite corners cut off.</summary>
public sealed class CutPanel : Decorator
{
    static DependencyProperty P<T>(string n, T d, FrameworkPropertyMetadataOptions o = FrameworkPropertyMetadataOptions.AffectsRender) => DependencyProperty.Register(n, typeof(T), typeof(CutPanel), new FrameworkPropertyMetadata(d, o));
    public static readonly DependencyProperty FillProperty = P<Brush?>(nameof(Fill), null), EdgeProperty = P<Brush?>(nameof(Edge), null), CutProperty = P(nameof(Cut), 12.0),
        PaddingProperty = P(nameof(Padding), new Thickness(), FrameworkPropertyMetadataOptions.AffectsMeasure);
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Edge { get => (Brush?)GetValue(EdgeProperty); set => SetValue(EdgeProperty, value); }
    public double Cut { get => (double)GetValue(CutProperty); set => SetValue(CutProperty, value); }
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
    protected override Size MeasureOverride(Size s)
    {
        double w = Padding.Left + Padding.Right, h = Padding.Top + Padding.Bottom;
        if (Child == null) return new(w, h);
        Child.Measure(new(Math.Max(0, s.Width - w), Math.Max(0, s.Height - h)));
        return new(Child.DesiredSize.Width + w, Child.DesiredSize.Height + h);
    }
    protected override Size ArrangeOverride(Size s)
    {
        Child?.Arrange(new(Padding.Left, Padding.Top, Math.Max(0, s.Width - Padding.Left - Padding.Right), Math.Max(0, s.Height - Padding.Top - Padding.Bottom)));
        return s;
    }
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 2 || ActualHeight < 2) return;
        dc.DrawGeometry(Fill, Edge == null ? null : new Pen(Edge, 1), Theme.Cut(new(0.5, 0.5, ActualWidth - 1, ActualHeight - 1), Cut));
    }
}

/// <summary>One drive, drawn as a ring that fills with used space and sweeps while scanning.</summary>
public sealed class DriveRing : ToggleButton
{
    public required string Root { get; init; }
    public string Label { get; init; } = "";
    public long Total { get; private set; }
    public long Free { get; private set; }
    public long Used => Total - Free;
    double _scan = -1, _angle;
    readonly DispatcherTimer _spin = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

    public DriveRing()
    {
        Template = null; Width = 250; Height = 310; Margin = new(0, 0, 26, 20); Cursor = Cursors.Hand;
        FocusVisualStyle = (Style)Application.Current.FindResource("Focus");
        _spin.Tick += (_, _) => { _angle = (_angle + 5) % 360; InvalidateVisual(); };
        Unloaded += (_, _) => _spin.Stop();
    }
    public void SetSpace(long total, long free)
    {
        Total = total; Free = free;
        AutomationProperties.SetName(this, $"{Label} {Root}, {Format.Size(free)} free of {Format.Size(total)}");
        InvalidateVisual();
    }
    /// <summary>Share scanned from 0 to 1, or -1 when no scan is running.</summary>
    public void SetScan(double share)
    {
        _scan = share;
        if (share >= 0 && SystemParameters.ClientAreaAnimation) _spin.Start(); else _spin.Stop();
        InvalidateVisual();
    }
    protected override void OnToggle() { if (_scan < 0) base.OnToggle(); }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    { base.OnPropertyChanged(e); if (e.Property == IsCheckedProperty || e.Property == IsMouseOverProperty) InvalidateVisual(); }

    static void Arc(DrawingContext dc, Pen pen, Point c, double r, double from, double sweep)
    {
        if (sweep <= 0.2) return;
        sweep = Math.Min(sweep, 359.9);
        Point At(double a) => new(c.X + r * Math.Sin(a * Math.PI / 180), c.Y - r * Math.Cos(a * Math.PI / 180));
        var g = new StreamGeometry();
        using (var x = g.Open()) { x.BeginFigure(At(from), false, false); x.ArcTo(At(from + sweep), new(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false); }
        g.Freeze(); dc.DrawGeometry(null, pen, g);
    }
    FormattedText Text(string s, double size, Color c, Typeface? f = null) => new(s, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, f ?? Theme.Face, size, Theme.B(c), VisualTreeHelper.GetDpi(this).PixelsPerDip)
    { MaxTextWidth = 240, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new(0, 0, ActualWidth, ActualHeight));
        bool on = IsChecked == true;
        var c = new Point(ActualWidth / 2, 122);
        double used = Total > 0 ? (double)Used / Total : 0;
        var tone = used > 0.9 ? Theme.Plasma : used > 0.75 ? Theme.Solar : Theme.Ion;
        double strength = on || _scan >= 0 ? 1 : IsMouseOver ? 0.8 : 0.5;

        var core = new RadialGradientBrush(Color.FromArgb((byte)(on ? 70 : 28), tone.R, tone.G, tone.B), Color.FromArgb(0, tone.R, tone.G, tone.B)) { RadiusX = 0.5, RadiusY = 0.5 };
        dc.DrawEllipse(core, null, c, 118, 118);
        for (int i = 0; i < 72; i++)
        {
            double a = i * Math.PI / 36, r1 = 108, r2 = i % 6 == 0 ? 116 : 112;
            dc.DrawLine(Theme.Pen(on ? tone : Theme.Seam, 1.2, on ? 0.75 : 1), new(c.X + r1 * Math.Sin(a), c.Y - r1 * Math.Cos(a)), new(c.X + r2 * Math.Sin(a), c.Y - r2 * Math.Cos(a)));
        }
        dc.DrawEllipse(Theme.B(Theme.Abyss), Theme.Pen(Theme.HullUp, 14), c, 92, 92);
        foreach (var (w, o) in new[] { (26.0, 0.08), (20.0, 0.14), (14.0, 1.0) }) Arc(dc, Theme.Pen(tone, w, o * strength), c, 92, 0, used * 360);
        if (_scan >= 0)
        {
            for (int i = 0; i < 24; i++) Arc(dc, Theme.Pen(Theme.Ink, 3, 0.9 * (1 - i / 24.0)), c, 76, _angle - i * 4, 4.4);
            var pct = Text($"{Math.Min(99, _scan * 100):0}%", 40, Theme.Ink, Theme.Light); dc.DrawText(pct, new(c.X - 120, c.Y - 34));
            dc.DrawText(Text("scanned", 15, Theme.Dim), new(c.X - 120, c.Y + 14));
        }
        else
        {
            dc.DrawText(Text(Format.Size(Free), 32, Theme.Ink, Theme.Light), new(c.X - 120, c.Y - 28));
            dc.DrawText(Text("free", 15, Theme.Dim), new(c.X - 120, c.Y + 12));
        }
        dc.DrawText(Text($"{Label} ({Root.TrimEnd('\\')})", 18, on ? Theme.Ink : Theme.Dim), new(c.X - 120, 250));
        dc.DrawText(Text($"{Format.Size(Used)} of {Format.Size(Total)} used", 14, Theme.Dim), new(c.X - 120, 276));
        if (on)
        {
            var m = new Point(c.X + 82, c.Y - 82);
            dc.DrawEllipse(Theme.B(Theme.Ion), Theme.Pen(Theme.Abyss, 3), m, 15, 15);
            var t = new StreamGeometry(); using (var x = t.Open()) { x.BeginFigure(new(m.X - 6, m.Y), false, false); x.PolyLineTo([new(m.X - 1.5, m.Y + 5), new(m.X + 7, m.Y - 5)], true, false); }
            dc.DrawGeometry(null, Theme.Pen(Theme.Abyss, 2.8), t);
        }
    }
}

/// <summary>The storage map. Bigger blocks take more space.</summary>
public sealed class MapView : FrameworkElement
{
    IReadOnlyList<Node> _items = [];
    long _small, _smallCount;
    Box[] _boxes = [];
    int _hover = -1;
    public Func<Node, bool> IsChosen = _ => false, IsLocked = _ => false;
    public event Action<Node>? Open, Toggle;
    public event Action<Node?>? Hover;

    public MapView() { ClipToBounds = true; }
    public void Show(IReadOnlyList<Node> items, long small, long smallCount)
    {
        _items = items.Where(i => i.Size > 0).Take(300).ToList();
        _small = small + items.Where(i => i.Size > 0).Skip(300).Sum(i => i.Size); _smallCount = smallCount;
        _hover = -1; Arrange2();
    }
    void Arrange2()
    {
        var sizes = _items.Select(i => i.Size).ToList();
        int at = sizes.FindIndex(s => s < _small); if (at < 0) at = sizes.Count;
        if (_small > 0) { sizes.Insert(at, _small); }
        _smallAt = _small > 0 ? at : -1;
        _boxes = Treemap.Layout(sizes, new(0, 0, ActualWidth, ActualHeight));
        InvalidateVisual();
    }
    int _smallAt = -1;
    Node? At(int box) => box < 0 || box == _smallAt ? null : _items[_smallAt >= 0 && box > _smallAt ? box - 1 : box];
    int Hit(Point p) { for (int i = 0; i < _boxes.Length; i++) { var b = _boxes[i]; if (p.X >= b.X && p.X < b.X + b.W && p.Y >= b.Y && p.Y < b.Y + b.H) return i; } return -1; }
    protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); Arrange2(); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = Hit(e.GetPosition(this)); if (h == _hover) return;
        _hover = h; var n = At(h); Cursor = n == null ? Cursors.Arrow : Cursors.Hand; Hover?.Invoke(n); InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e) { _hover = -1; Hover?.Invoke(null); InvalidateVisual(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (At(Hit(e.GetPosition(this))) is not { } n) return;
        if (n.IsFolder && (Keyboard.Modifiers & ModifierKeys.Control) == 0) Open?.Invoke(n); else Toggle?.Invoke(n);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Theme.B(Theme.Abyss), null, new(0, 0, ActualWidth, ActualHeight));
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < _boxes.Length; i++)
        {
            var b = _boxes[i]; if (b.W < 3 || b.H < 3) continue;
            var n = At(i); var r = new Rect(b.X + 1.5, b.Y + 1.5, Math.Max(1, b.W - 3), Math.Max(1, b.H - 3));
            var col = Theme.Of(n?.Kind ?? FileKind.Other);
            bool chosen = n != null && IsChosen(n), locked = n != null && IsLocked(n), hot = i == _hover;
            if (chosen) col = Theme.Plasma;
            double k = locked ? 0.45 : 1;
            var shape = Theme.Cut(r, 9);
            var fill = new LinearGradientBrush(Color.FromArgb((byte)((hot ? 120 : chosen ? 130 : 82) * k), col.R, col.G, col.B), Color.FromArgb((byte)((hot ? 60 : chosen ? 80 : 26) * k), col.R, col.G, col.B), 55);
            dc.DrawGeometry(fill, null, shape);
            bool label = r.Width > 62 && r.Height > 30;
            dc.PushClip(shape);
            if (n is { IsFolder: true } && r.Width > 90 && r.Height > 84)
            {
                // A faint preview of what is one level down.
                var kids = n.Children.Where(c => c.Size > 0).Take(40).ToList();
                var inner = Treemap.Layout(kids.Select(c => c.Size).ToList(), new(r.X + 8, r.Y + 50, r.Width - 16, (r.Height - 58) * Math.Clamp((double)kids.Sum(c => c.Size) / n.Size, 0.05, 1)));
                for (int j = 0; j < inner.Length; j++)
                    if (inner[j].W > 5 && inner[j].H > 5)
                        dc.DrawGeometry(Theme.B(Theme.Of(kids[j].Kind), 0.13 * k), Theme.Pen(Theme.Of(kids[j].Kind), 1, 0.34 * k), Theme.Cut(new(inner[j].X + 1, inner[j].Y + 1, inner[j].W - 2, inner[j].H - 2), 5));
            }
            if (label)
            {
                FormattedText T(string s, double size, Color c) => new(s, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Theme.Face, size, Theme.B(c), ppd) { MaxTextWidth = Math.Max(1, r.Width - 22), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                var title = n == null ? Format.Count(_smallCount, "smaller file", "smaller files") : n.Name.TrimEnd('\\');
                dc.DrawText(T(title, 14.5, Theme.Ink), new(r.X + 12, r.Y + 7));
                if (r.Height > 48) dc.DrawText(T(Format.Size(n?.Size ?? _small) + (locked ? ", protected" : ""), 13, locked ? Theme.Dim : Theme.Ink), new(r.X + 12, r.Y + 26));
            }
            dc.Pop();
            dc.DrawGeometry(null, Theme.Pen(col, hot || chosen ? 2 : 1, (hot || chosen ? 1 : 0.6) * k), shape);
        }
    }
}

using System.Globalization;
using System.Text;

namespace RaytopusStudio.Core.Maps;

public sealed class Polyline
{
    readonly List<(double X, double Y)> _pts;
    readonly double[] _at; // başlangıca uzaklık

    public IReadOnlyList<(double X, double Y)> Points => _pts;
    public bool Closed { get; }
    public double Length => _at[^1];

    public Polyline(IEnumerable<(double X, double Y)> points, bool closed)
    {
        _pts = new();
        foreach (var p in points)
            if (_pts.Count == 0 || Distance(_pts[^1], p) > 1e-9) _pts.Add(p);
        if (_pts.Count == 0) throw new ArgumentException("empty line");
        if (closed && _pts.Count > 2 && Distance(_pts[0], _pts[^1]) > 1e-9) _pts.Add(_pts[0]);
        Closed = closed && _pts.Count > 2;
        _at = new double[_pts.Count];
        for (int i = 1; i < _pts.Count; i++) _at[i] = _at[i - 1] + Distance(_pts[i - 1], _pts[i]);
    }

    static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // kapalı çizgide tur atar
    public (double X, double Y) PointAt(double s)
    {
        if (Length <= 0) return _pts[0];
        if (Closed) s = (s % Length + Length) % Length;
        s = Math.Clamp(s, 0, Length);
        int i = Array.BinarySearch(_at, s);
        if (i >= 0) return _pts[i];
        i = ~i;
        double t = (s - _at[i - 1]) / (_at[i] - _at[i - 1]);
        return (_pts[i - 1].X + (_pts[i].X - _pts[i - 1].X) * t, _pts[i - 1].Y + (_pts[i].Y - _pts[i - 1].Y) * t);
    }

    public double Project((double X, double Y) q)
    {
        double best = double.MaxValue, at = 0;
        for (int i = 1; i < _pts.Count; i++)
        {
            var (a, b) = (_pts[i - 1], _pts[i]);
            double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
            double t = len2 <= 0 ? 0 : Math.Clamp(((q.X - a.X) * dx + (q.Y - a.Y) * dy) / len2, 0, 1);
            double d = Distance((a.X + dx * t, a.Y + dy * t), q);
            if (d < best - 1e-12) { best = d; at = _at[i - 1] + Math.Sqrt(len2) * t; }
        }
        return at;
    }

    // kapalı çizgide başlangıcın üzerinden geçebilir
    public List<(double X, double Y)> Slice(double from, double to)
    {
        if (!Closed) { from = Math.Clamp(from, 0, Length); to = Math.Clamp(to, 0, Length); }
        var list = new List<(double X, double Y)> { PointAt(from) };
        int laps = Closed ? (int)Math.Floor(from / Length) : 0;
        for (double shift = laps * Length; shift <= to; shift += Length)
        {
            for (int i = 0; i < _pts.Count; i++)
                if (_at[i] + shift > from + 1e-9 && _at[i] + shift < to - 1e-9 && Distance(list[^1], _pts[i]) > 1e-9) list.Add(_pts[i]);
            if (!Closed || Length <= 0) break;
        }
        var end = PointAt(to);
        if (Distance(list[^1], end) > 1e-9) list.Add(end);
        return list;
    }
}

// SVG yolunun işe yarayan kısmı: M L H V C A Z
public sealed class VectorPath
{
    enum Op { Move, Line, Cubic, Close }
    readonly record struct Step(Op Op, double X, double Y, double X1 = 0, double Y1 = 0, double X2 = 0, double Y2 = 0);

    readonly List<Step> _steps;

    VectorPath(List<Step> steps) => _steps = steps;

    public static VectorPath Parse(string text)
    {
        var steps = new List<Step>();
        int i = 0;
        char cmd = '\0';
        double x = 0, y = 0, sx = 0, sy = 0; // geçerli nokta, alt yolun başı

        void Skip() { while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == ',')) i++; }
        FormatException Bad(string why) => new($"could not read the path ({why}, character {i}): {(text.Length > 60 ? text[..60] + "…" : text)}");
        double Num()
        {
            Skip();
            int s = i;
            if (i < text.Length && text[i] is '+' or '-') i++;
            while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) i++;
            if (i < text.Length && text[i] is 'e' or 'E')
            {
                i++;
                if (i < text.Length && text[i] is '+' or '-') i++;
                while (i < text.Length && char.IsDigit(text[i])) i++;
            }
            if (s == i || !double.TryParse(text.AsSpan(s, i - s), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v)) throw Bad("a number was expected");
            return v;
        }
        bool Flag()
        {
            Skip();
            if (i >= text.Length || text[i] is not ('0' or '1')) throw Bad("0 or 1 was expected");
            return text[i++] == '1';
        }

        while (true)
        {
            Skip();
            if (i >= text.Length) break;
            if (char.IsLetter(text[i])) cmd = text[i++];
            else if (cmd == '\0') throw Bad("a command was expected");
            else if (cmd is 'Z' or 'z') throw Bad("no number can follow Z");
            if (steps.Count == 0 && cmd is not ('M' or 'm')) throw Bad("the path must start with M");

            bool rel = char.IsLower(cmd);
            double ox = rel ? x : 0, oy = rel ? y : 0;
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                    x = ox + Num(); y = oy + Num();
                    (sx, sy) = (x, y);
                    steps.Add(new(Op.Move, x, y));
                    cmd = rel ? 'l' : 'L'; // ardından gelen çiftler çizgi
                    break;
                case 'L': x = ox + Num(); y = oy + Num(); steps.Add(new(Op.Line, x, y)); break;
                case 'H': x = ox + Num(); steps.Add(new(Op.Line, x, y)); break;
                case 'V': y = oy + Num(); steps.Add(new(Op.Line, x, y)); break;
                case 'C':
                {
                    double x1 = ox + Num(), y1 = oy + Num(), x2 = ox + Num(), y2 = oy + Num();
                    x = ox + Num(); y = oy + Num();
                    steps.Add(new(Op.Cubic, x, y, x1, y1, x2, y2));
                    break;
                }
                case 'A':
                {
                    double rx = Num(), ry = Num(), angle = Num();
                    bool large = Flag(), sweep = Flag();
                    double ex = ox + Num(), ey = oy + Num();
                    Arc(steps, x, y, rx, ry, angle, large, sweep, ex, ey);
                    (x, y) = (ex, ey);
                    break;
                }
                case 'Z': steps.Add(new(Op.Close, sx, sy)); (x, y) = (sx, sy); break;
                default: throw Bad($"unknown command '{cmd}'");
            }
        }
        if (steps.Count < 2) throw new FormatException("empty path");
        return new VectorPath(steps);
    }

    // yayı en çok 90 derecelik eğrilere böler
    static void Arc(List<Step> steps, double x0, double y0, double rx, double ry, double degrees, bool large, bool sweep, double x, double y)
    {
        rx = Math.Abs(rx); ry = Math.Abs(ry);
        if (rx < 1e-9 || ry < 1e-9 || (Math.Abs(x - x0) < 1e-12 && Math.Abs(y - y0) < 1e-12)) { steps.Add(new(Op.Line, x, y)); return; }
        double phi = degrees * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (x0 - x) / 2, dy = (y0 - y) / 2;
        double px = cos * dx + sin * dy, py = -sin * dx + cos * dy;
        double fit = px * px / (rx * rx) + py * py / (ry * ry);
        if (fit > 1) { rx *= Math.Sqrt(fit); ry *= Math.Sqrt(fit); }
        double den = rx * rx * py * py + ry * ry * px * px;
        double k = Math.Sqrt(Math.Max(0, (rx * rx * ry * ry - den) / den)) * (large == sweep ? -1 : 1);
        double cxp = k * rx * py / ry, cyp = -k * ry * px / rx;
        double cx = cos * cxp - sin * cyp + (x0 + x) / 2, cy = sin * cxp + cos * cyp + (y0 + y) / 2;
        double a = Math.Atan2((py - cyp) / ry, (px - cxp) / rx), b = Math.Atan2((-py - cyp) / ry, (-px - cxp) / rx), turn = b - a;
        if (!sweep && turn > 0) turn -= 2 * Math.PI;
        if (sweep && turn < 0) turn += 2 * Math.PI;
        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) / (Math.PI / 2) - 1e-9));
        double part = turn / n, t = 4.0 / 3 * Math.Tan(part / 4);
        (double X, double Y) At(double ux, double uy) => (cx + rx * cos * ux - ry * sin * uy, cy + rx * sin * ux + ry * cos * uy);
        for (int i = 0; i < n; i++)
        {
            double a1 = a + i * part, a2 = a1 + part;
            var p1 = At(Math.Cos(a1) - t * Math.Sin(a1), Math.Sin(a1) + t * Math.Cos(a1));
            var p2 = At(Math.Cos(a2) + t * Math.Sin(a2), Math.Sin(a2) - t * Math.Cos(a2));
            var e = i == n - 1 ? (x, y) : At(Math.Cos(a2), Math.Sin(a2));
            steps.Add(new(Op.Cubic, e.Item1, e.Item2, p1.X, p1.Y, p2.X, p2.Y));
        }
    }

    public VectorPath Map(double scale, double dx = 0, double dy = 0) => new(_steps.Select(s =>
        new Step(s.Op, s.X * scale + dx, s.Y * scale + dy, s.X1 * scale + dx, s.Y1 * scale + dy, s.X2 * scale + dx, s.Y2 * scale + dy)).ToList());

    public List<Polyline> Flatten()
    {
        const int curve = 14;
        var all = new List<Polyline>();
        var pts = new List<(double X, double Y)>();
        void End(bool closed) { if (pts.Count > 1) all.Add(new Polyline(pts, closed)); pts = new(); }
        foreach (var s in _steps)
        {
            switch (s.Op)
            {
                case Op.Move: End(false); pts.Add((s.X, s.Y)); break;
                case Op.Line: pts.Add((s.X, s.Y)); break;
                case Op.Cubic:
                    var p = pts[^1];
                    for (int i = 1; i <= curve; i++)
                    {
                        double t = i / (double)curve, u = 1 - t;
                        pts.Add((u * u * u * p.X + 3 * u * u * t * s.X1 + 3 * u * t * t * s.X2 + t * t * t * s.X,
                                 u * u * u * p.Y + 3 * u * u * t * s.Y1 + 3 * u * t * t * s.Y2 + t * t * t * s.Y));
                    }
                    break;
                case Op.Close: End(true); pts.Add((s.X, s.Y)); break;
            }
        }
        End(false);
        return all;
    }

    public (double X, double Y, double W, double H) Bounds()
    {
        var p = Flatten().SelectMany(l => l.Points).ToList();
        if (p.Count == 0) return default;
        double x = p.Min(q => q.X), y = p.Min(q => q.Y);
        return (x, y, p.Max(q => q.X) - x, p.Max(q => q.Y) - y);
    }

    static string N(double v) => (Math.Abs(v) < 5e-5 ? 0 : v).ToString("0.####", CultureInfo.InvariantCulture);

    public override string ToString()
    {
        var sb = new StringBuilder();
        foreach (var s in _steps)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(s.Op switch
            {
                Op.Move => $"M{N(s.X)},{N(s.Y)}",
                Op.Line => $"L{N(s.X)},{N(s.Y)}",
                Op.Cubic => $"C{N(s.X1)},{N(s.Y1)} {N(s.X2)},{N(s.Y2)} {N(s.X)},{N(s.Y)}",
                _ => "Z",
            });
        }
        return sb.ToString();
    }

    public static string FromPoints(IReadOnlyList<(double X, double Y)> pts, bool closed, double dx = 0, double dy = 0)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < pts.Count; i++) sb.Append(i == 0 ? "M" : " L").Append(N(pts[i].X + dx)).Append(',').Append(N(pts[i].Y + dy));
        if (closed) sb.Append(" Z");
        return sb.ToString();
    }
}

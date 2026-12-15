using System.Windows;
using System.Windows.Media;

namespace PandaBench.App.Views;

internal static class ChartGeometryHelper
{
    public static StreamGeometry CreateMonotoneSplineGeometry(
        IReadOnlyList<Point> points,
        double yMin,
        double yMax)
    {
        var geometry = new StreamGeometry();
        if (points.Count == 0)
        {
            geometry.Freeze();
            return geometry;
        }

        using (var ctx = geometry.Open())
        {
            var (m, clampedPts) = ComputeFritschCarlsonTangents(points, yMin, yMax);
            ctx.BeginFigure(clampedPts[0], isFilled: false, isClosed: false);

            if (clampedPts.Length == 2)
            {
                ctx.LineTo(clampedPts[1], isStroked: true, isSmoothJoin: true);
            }
            else if (clampedPts.Length >= 3)
            {
                for (var i = 0; i < clampedPts.Length - 1; i++)
                {
                    var dx = (clampedPts[i + 1].X - clampedPts[i].X) / 3.0;
                    var c1 = new Point(
                        clampedPts[i].X + dx,
                        Math.Clamp(clampedPts[i].Y + m[i] * dx, yMin, yMax));
                    var c2 = new Point(
                        clampedPts[i + 1].X - dx,
                        Math.Clamp(clampedPts[i + 1].Y - m[i + 1] * dx, yMin, yMax));
                    ctx.BezierTo(c1, c2, clampedPts[i + 1], isStroked: true, isSmoothJoin: true);
                }
            }
        }

        geometry.Freeze();
        return geometry;
    }

    public static StreamGeometry CreateMonotoneAreaGeometry(
        IReadOnlyList<Point> points,
        double baselineY,
        double yMin,
        double yMax)
    {
        var geometry = new StreamGeometry();
        if (points.Count < 2)
        {
            geometry.Freeze();
            return geometry;
        }

        using (var ctx = geometry.Open())
        {
            var (m, clampedPts) = ComputeFritschCarlsonTangents(points, yMin, yMax);
            ctx.BeginFigure(new Point(clampedPts[0].X, baselineY), isFilled: true, isClosed: true);
            ctx.LineTo(clampedPts[0], isStroked: false, isSmoothJoin: false);

            if (clampedPts.Length == 2)
            {
                ctx.LineTo(clampedPts[1], isStroked: false, isSmoothJoin: false);
            }
            else
            {
                for (var i = 0; i < clampedPts.Length - 1; i++)
                {
                    var dx = (clampedPts[i + 1].X - clampedPts[i].X) / 3.0;
                    var c1 = new Point(
                        clampedPts[i].X + dx,
                        Math.Clamp(clampedPts[i].Y + m[i] * dx, yMin, yMax));
                    var c2 = new Point(
                        clampedPts[i + 1].X - dx,
                        Math.Clamp(clampedPts[i + 1].Y - m[i + 1] * dx, yMin, yMax));
                    ctx.BezierTo(c1, c2, clampedPts[i + 1], isStroked: false, isSmoothJoin: false);
                }
            }

            ctx.LineTo(new Point(clampedPts[^1].X, baselineY), isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static (double[] Tangents, Point[] ClampedPoints) ComputeFritschCarlsonTangents(
        IReadOnlyList<Point> points,
        double yMin,
        double yMax)
    {
        var n = points.Count;
        var clamped = new Point[n];
        for (var i = 0; i < n; i++)
        {
            clamped[i] = new Point(points[i].X, Math.Clamp(points[i].Y, yMin, yMax));
        }

        var m = new double[n];
        if (n < 2)
        {
            return (m, clamped);
        }

        var d = new double[n - 1];
        for (var i = 0; i < n - 1; i++)
        {
            var dx = Math.Max(1e-6, clamped[i + 1].X - clamped[i].X);
            d[i] = (clamped[i + 1].Y - clamped[i].Y) / dx;
        }

        m[0] = d[0];
        m[n - 1] = d[n - 2];
        for (var i = 1; i < n - 1; i++)
        {
            if (d[i - 1] * d[i] <= 0.0)
            {
                m[i] = 0.0;
            }
            else
            {
                var dx0 = clamped[i].X - clamped[i - 1].X;
                var dx1 = clamped[i + 1].X - clamped[i].X;
                var w1 = 2.0 * dx1 + dx0;
                var w2 = dx1 + 2.0 * dx0;
                m[i] = (w1 + w2) / (w1 / d[i - 1] + w2 / d[i]);
            }
        }

        for (var i = 0; i < n - 1; i++)
        {
            if (Math.Abs(d[i]) < 1e-9)
            {
                m[i] = 0.0;
                m[i + 1] = 0.0;
            }
            else
            {
                var a = m[i] / d[i];
                var b = m[i + 1] / d[i];
                var s = a * a + b * b;
                if (s > 9.0)
                {
                    var tau = 3.0 / Math.Sqrt(s);
                    m[i] = tau * a * d[i];
                    m[i + 1] = tau * b * d[i];
                }
            }
        }

        return (m, clamped);
    }
}

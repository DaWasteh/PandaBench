using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PandaBench.App.Themes;
using PandaBench.Core;

namespace PandaBench.App.Views;

public sealed class ReasoningScalingCanvas : Canvas
{
    private ReasoningScalingCohort? _cohort;
    private bool _showPillarLines = true;

    public ReasoningScalingCanvas()
    {
        ClipToBounds = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
    }

    public bool ShowPillarLines
    {
        get => _showPillarLines;
        set
        {
            if (_showPillarLines != value)
            {
                _showPillarLines = value;
                Redraw();
            }
        }
    }

    public void SetCohort(ReasoningScalingCohort? cohort)
    {
        _cohort = cohort;
        Redraw();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.ThemeChanged += OnThemeChanged;
        Redraw();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Redraw();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void Redraw()
    {
        Children.Clear();

        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 80 || height < 80)
        {
            return;
        }

        var palette = ThemeManager.CurrentPalette;
        var surfaceBrush = CreateFrozenBrush(palette.BgSurface);
        var textPrimaryBrush = CreateFrozenBrush(palette.TextPrimary);
        var textSecondaryBrush = CreateFrozenBrush(palette.TextSecondary);
        var gridBrush = CreateFrozenBrush(palette.ChartGrid);
        var skyBrush = CreateFrozenBrush(palette.AccentSky);
        var emeraldBrush = CreateFrozenBrush(palette.AccentEmerald);
        var emeraldSoftBrush = CreateFrozenBrush(palette.AccentEmeraldSoft);
        var emeraldTextBrush = CreateFrozenBrush(palette.AccentEmeraldText);
        var violetBrush = CreateFrozenBrush(palette.AccentViolet);
        var amberBrush = CreateFrozenBrush(palette.AccentAmber);
        var barFillBrush = CreateFrozenBrush(palette.ChartThinkBar);
        var barStrokeBrush = CreateFrozenBrush(Color.FromArgb(145, palette.AccentViolet.R, palette.AccentViolet.G, palette.AccentViolet.B));

        if (_cohort is null || _cohort.Points.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "Für die Reasoning-Scaling-Kurve werden mindestens 2 Reasoning-Levels desselben Modells (+ Backend & KV-Cache) benötigt.",
                Foreground = textSecondaryBrush,
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = Math.Max(140, width - 48)
            };
            emptyText.Measure(new Size(width - 48, height));
            SetLeft(emptyText, Math.Max(16, (width - emptyText.DesiredSize.Width) / 2.0));
            SetTop(emptyText, Math.Max(16, (height - emptyText.DesiredSize.Height) / 2.0));
            Children.Add(emptyText);
            return;
        }

        var legendPanel = BuildLegendPanel(
            skyBrush,
            barFillBrush,
            barStrokeBrush,
            emeraldBrush,
            amberBrush,
            violetBrush,
            textPrimaryBrush,
            textSecondaryBrush,
            width,
            _showPillarLines);
        legendPanel.Measure(new Size(Math.Max(120, width - 16), double.PositiveInfinity));
        SetLeft(legendPanel, 8);
        SetTop(legendPanel, 4);
        Children.Add(legendPanel);

        const double padL = 48;
        const double padR = 54;
        const double padB = 34;
        var padT = Math.Max(34, legendPanel.DesiredSize.Height + 14);
        var plotW = Math.Max(40, width - padL - padR);
        var plotH = Math.Max(40, height - padT - padB);

        var points = _cohort.Points;
        var rawMaxThink = points.Max(p => p.MeanThinkingTokensPerItem);
        var maxThinkAxis = ComputeNiceAxisCeiling(rawMaxThink);

        double XForIndex(int index)
        {
            if (points.Count == 1)
            {
                return padL + plotW / 2.0;
            }

            var step = plotW / points.Count;
            return padL + step * (index + 0.5);
        }

        double YForBps(long bps) => padT + (1.0 - Math.Clamp(bps, 0L, 10_000L) / 10_000.0) * plotH;
        double YForTokens(long tokens) => padT + (1.0 - Math.Clamp(tokens / (double)maxThinkAxis, 0.0, 1.0)) * plotH;

        // Horizontal gridlines + Left Y labels (%) + Right Y labels (Think Tokens).
        var inv = CultureInfo.InvariantCulture;
        for (var tick = 0; tick <= 4; tick++)
        {
            var bps = tick * 2_500L;
            var y = YForBps(bps);
            Children.Add(new Line
            {
                X1 = padL,
                Y1 = y,
                X2 = padL + plotW,
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 1.0
            });

            var leftLbl = new TextBlock
            {
                Text = $"{bps / 100}%",
                Foreground = textSecondaryBrush,
                FontSize = 10.5
            };
            leftLbl.Measure(new Size(50, 20));
            SetLeft(leftLbl, Math.Max(2, padL - leftLbl.DesiredSize.Width - 6));
            SetTop(leftLbl, y - leftLbl.DesiredSize.Height / 2.0);
            Children.Add(leftLbl);

            var tokVal = (long)Math.Round(maxThinkAxis * (tick / 4.0));
            var rightLbl = new TextBlock
            {
                Text = FormatCompactTokens(tokVal, inv),
                Foreground = violetBrush,
                FontSize = 10.5
            };
            rightLbl.Measure(new Size(54, 20));
            SetLeft(rightLbl, padL + plotW + 6);
            SetTop(rightLbl, y - rightLbl.DesiredSize.Height / 2.0);
            Children.Add(rightLbl);
        }

        // Translucent Thinking-Token bars behind score lines.
        var slotW = plotW / Math.Max(1, points.Count);
        var barW = Math.Clamp(slotW * 0.44, 16, 54);
        var baselineY = padT + plotH;

        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var cx = XForIndex(i);
            var barTop = YForTokens(p.MeanThinkingTokensPerItem);
            var barH = Math.Max(2, baselineY - barTop);

            var rect = new Rectangle
            {
                Width = barW,
                Height = barH,
                RadiusX = 4,
                RadiusY = 4,
                Fill = barFillBrush,
                Stroke = barStrokeBrush,
                StrokeThickness = 1.0,
                ToolTip = BuildPointTooltip(p, _cohort.BaselineLevel, inv)
            };
            SetLeft(rect, cx - barW / 2.0);
            SetTop(rect, barTop);
            Children.Add(rect);

            var xLbl = new TextBlock
            {
                Text = p.ReasoningLevel,
                Foreground = p.IsRecommendedSweetSpot ? emeraldTextBrush : textPrimaryBrush,
                FontSize = 11,
                FontWeight = p.IsRecommendedSweetSpot ? FontWeights.Bold : FontWeights.SemiBold
            };
            xLbl.Measure(new Size(80, 20));
            SetLeft(xLbl, cx - xLbl.DesiredSize.Width / 2.0);
            SetTop(xLbl, baselineY + 8);
            Children.Add(xLbl);
        }

        // Optional subtle pillar splines (all 6 pillars).
        if (_showPillarLines && points.Count >= 2)
        {
            DrawSubtlePillarLine(points, p => p.CodeHybridBps, XForIndex, YForBps, padT, padT + plotH, CreateFrozenBrush(Color.FromArgb(145, palette.AccentSky.R, palette.AccentSky.G, palette.AccentSky.B)));
            DrawSubtlePillarLine(points, p => p.RulerCtxBps, XForIndex, YForBps, padT, padT + plotH, CreateFrozenBrush(Color.FromArgb(145, palette.AccentViolet.R, palette.AccentViolet.G, palette.AccentViolet.B)));
            DrawSubtlePillarLine(points, p => p.BfclToolsBps, XForIndex, YForBps, padT, padT + plotH, CreateFrozenBrush(Color.FromArgb(145, palette.AccentEmerald.R, palette.AccentEmerald.G, palette.AccentEmerald.B)));
            DrawSubtlePillarLine(points, p => p.OneShotRepoBps, XForIndex, YForBps, padT, padT + plotH, CreateFrozenBrush(Color.FromArgb(145, palette.AccentAmber.R, palette.AccentAmber.G, palette.AccentAmber.B)));
            DrawSubtlePillarLine(points, p => p.BidiPerturbBps, XForIndex, YForBps, padT, padT + plotH, CreateFrozenBrush(Color.FromArgb(145, palette.AccentRose.R, palette.AccentRose.G, palette.AccentRose.B)));
            if (points.Any(p => p.HasAgenticHarness))
            {
                DrawSubtlePillarLine(points, p => p.AgenticHarnessBps, XForIndex, YForBps, padT, padT + plotH, CreateFrozenBrush(Color.FromArgb(155, 6, 182, 212)));
            }
        }

        // Bold primary CompositeHarmonicBps smooth spline + subtle fill.
        if (points.Count >= 2)
        {
            var mainPts = new List<Point>(points.Count);
            for (var i = 0; i < points.Count; i++)
            {
                mainPts.Add(new Point(XForIndex(i), YForBps(points[i].CompositeHarmonicBps)));
            }

            var areaFill = new LinearGradientBrush(
                Color.FromArgb(44, palette.AccentSky.R, palette.AccentSky.G, palette.AccentSky.B),
                Color.FromArgb(4, palette.AccentSky.R, palette.AccentSky.G, palette.AccentSky.B),
                90);
            areaFill.Freeze();
            Children.Add(new System.Windows.Shapes.Path
            {
                Data = ChartGeometryHelper.CreateMonotoneAreaGeometry(mainPts, baselineY, padT, baselineY),
                Fill = areaFill
            });

            Children.Add(new System.Windows.Shapes.Path
            {
                Data = ChartGeometryHelper.CreateMonotoneSplineGeometry(mainPts, padT, baselineY),
                Stroke = skyBrush,
                StrokeThickness = 2.8,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }

        // Data points + Sweet-Spot star highlight.
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var cx = XForIndex(i);
            var cy = YForBps(p.CompositeHarmonicBps);

            if (p.IsRecommendedSweetSpot)
            {
                var halo = new Ellipse
                {
                    Width = 24,
                    Height = 24,
                    Fill = emeraldSoftBrush,
                    Stroke = emeraldBrush,
                    StrokeThickness = 1.6,
                    Opacity = 0.9
                };
                SetLeft(halo, cx - 12);
                SetTop(halo, cy - 12);
                Children.Add(halo);

                var star = CreateStarPolygon(cx, cy, outerRadius: 8.5, innerRadius: 3.9, fill: emeraldBrush, stroke: surfaceBrush);
                Children.Add(star);

                var badge = new Border
                {
                    Background = emeraldSoftBrush,
                    BorderBrush = emeraldBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 2, 6, 2),
                    Child = new TextBlock
                    {
                        Text = $"★ Sweet-Spot ({(p.CompositeHarmonicBps / 100.0).ToString("0.0", inv)}%)",
                        Foreground = emeraldTextBrush,
                        FontSize = 10.5,
                        FontWeight = FontWeights.Bold
                    }
                };
                badge.Measure(new Size(180, 30));
                var bx = Math.Clamp(cx - badge.DesiredSize.Width / 2.0, padL, Math.Max(padL, padL + plotW - badge.DesiredSize.Width));
                var by = cy - 16 - badge.DesiredSize.Height >= padT
                    ? cy - 16 - badge.DesiredSize.Height
                    : Math.Min(baselineY - badge.DesiredSize.Height - 4, cy + 16);
                SetLeft(badge, bx);
                SetTop(badge, by);
                Children.Add(badge);
            }
            else if (p.IsParetoOptimal)
            {
                var ring = new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = surfaceBrush,
                    Stroke = skyBrush,
                    StrokeThickness = 2.6
                };
                SetLeft(ring, cx - 6);
                SetTop(ring, cy - 6);
                Children.Add(ring);
            }
            else
            {
                var dot = new Ellipse
                {
                    Width = 9,
                    Height = 9,
                    Fill = skyBrush,
                    Stroke = surfaceBrush,
                    StrokeThickness = 1.5
                };
                SetLeft(dot, cx - 4.5);
                SetTop(dot, cy - 4.5);
                Children.Add(dot);
            }

            var hitTarget = new Ellipse
            {
                Width = 24,
                Height = 24,
                Fill = Brushes.Transparent,
                ToolTip = BuildPointTooltip(p, _cohort.BaselineLevel, inv)
            };
            SetLeft(hitTarget, cx - 12);
            SetTop(hitTarget, cy - 12);
            Children.Add(hitTarget);
        }
    }

    private void DrawSubtlePillarLine(
        IReadOnlyList<ReasoningLevelPoint> points,
        Func<ReasoningLevelPoint, long> selector,
        Func<int, double> xForIndex,
        Func<long, double> yForBps,
        double yMin,
        double yMax,
        Brush stroke)
    {
        var pts = new List<Point>(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            pts.Add(new Point(xForIndex(i), yForBps(selector(points[i]))));
        }

        Children.Add(new System.Windows.Shapes.Path
        {
            Data = ChartGeometryHelper.CreateMonotoneSplineGeometry(pts, yMin, yMax),
            Stroke = stroke,
            StrokeThickness = 1.35,
            StrokeDashArray = new DoubleCollection { 4, 3 }
        });
    }

    private static WrapPanel BuildLegendPanel(
        Brush skyBrush,
        Brush barFillBrush,
        Brush barStrokeBrush,
        Brush emeraldBrush,
        Brush amberBrush,
        Brush violetBrush,
        Brush textPrimaryBrush,
        Brush textSecondaryBrush,
        double totalWidth,
        bool showPillarLines)
    {
        var panel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            MaxWidth = Math.Max(120, totalWidth - 16)
        };

        void AddItem(UIElement marker, string text, Brush foreground)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 12, 4)
            };
            row.Children.Add(marker);
            row.Children.Add(new TextBlock
            {
                Text = text,
                Foreground = foreground,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            });
            panel.Children.Add(row);
        }

        AddItem(
            new Rectangle { Width = 14, Height = 3, Fill = skyBrush, RadiusX = 1.5, RadiusY = 1.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) },
            "Harmonic Score (%)",
            textPrimaryBrush);

        AddItem(
            new Rectangle { Width = 10, Height = 10, Fill = barFillBrush, Stroke = barStrokeBrush, StrokeThickness = 1, RadiusX = 2, RadiusY = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) },
            "Think-Tok / Task",
            textPrimaryBrush);

        AddItem(
            new TextBlock { Text = "★", Foreground = emeraldBrush, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) },
            "Sweet-Spot",
            textPrimaryBrush);

        AddItem(
            new Ellipse { Width = 9, Height = 9, Stroke = skyBrush, StrokeThickness = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) },
            "Pareto-Optimal",
            textSecondaryBrush);

        if (showPillarLines)
        {
            AddItem(
                new TextBlock { Text = "---", Foreground = textSecondaryBrush, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) },
                "Säulen (Code · RULER · BFCL · OneShot · Bidi · Agentic)",
                textSecondaryBrush);
            _ = amberBrush;
            _ = violetBrush;
        }

        return panel;
    }

    private static Polygon CreateStarPolygon(double cx, double cy, double outerRadius, double innerRadius, Brush fill, Brush stroke)
    {
        var pts = new PointCollection();
        for (var i = 0; i < 10; i++)
        {
            var angle = -Math.PI / 2.0 + i * Math.PI / 5.0;
            var r = i % 2 == 0 ? outerRadius : innerRadius;
            pts.Add(new Point(cx + Math.Cos(angle) * r, cy + Math.Sin(angle) * r));
        }

        return new Polygon
        {
            Points = pts,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = 1.2
        };
    }

    private static long ComputeNiceAxisCeiling(long rawMax)
    {
        if (rawMax <= 100) return 100;
        if (rawMax <= 500) return ((rawMax + 99) / 100) * 100;
        if (rawMax <= 2_000) return ((rawMax + 399) / 400) * 400;
        if (rawMax <= 10_000) return ((rawMax + 1_999) / 2_000) * 2_000;
        return ((rawMax + 3_999) / 4_000) * 4_000;
    }

    private static string FormatCompactTokens(long tokens, CultureInfo inv)
        => tokens >= 1000 ? $"{(tokens / 1000.0).ToString("0.#", inv)}k" : tokens.ToString(inv);

    private static string BuildPointTooltip(ReasoningLevelPoint p, string baselineLevel, CultureInfo inv)
    {
        var isBase = string.Equals(p.ReasoningLevel, baselineLevel, StringComparison.OrdinalIgnoreCase);
        var status = p.IsRecommendedSweetSpot ? "★ Sweet-Spot (Pareto)" : (p.IsParetoOptimal ? "Pareto-Optimal" : "Dominiert");
        var deltaText = isBase ? "Basis" : $"{(p.DeltaVsBaselineHarmonicBps / 100.0).ToString("+0.00;-0.00;0.00", inv)} pp";
        var holmText = isBase ? "—" : (p.HolmAdjustedPValueVsBaselineBps / 10_000.0).ToString("0.0000", inv);

        return string.Join("\n",
            $"{p.DisplayLabel} [{p.ReasoningLevel}] · {status}",
            $"Harmonic: {(p.CompositeHarmonicBps / 100.0).ToString("0.00", inv)}% (Δ {deltaText}) · Arithm.: {(p.CompositeArithmeticBps / 100.0).ToString("0.00", inv)}%",
            $"Säulen: Code {(p.CodeHybridBps / 100.0).ToString("0.0", inv)}% · RULER {(p.RulerCtxBps / 100.0).ToString("0.0", inv)}% · BFCL {(p.BfclToolsBps / 100.0).ToString("0.0", inv)}% · OneShot {(p.OneShotRepoBps / 100.0).ToString("0.0", inv)}% · Bidi {(p.BidiPerturbBps / 100.0).ToString("0.0", inv)}% · Agentic {(p.HasAgenticHarness ? (p.AgenticHarnessBps / 100.0).ToString("0.0", inv) + "%" : "—")}",
            $"Think-Tok/Task: {p.MeanThinkingTokensPerItem.ToString("N0", inv)} ({(p.ThinkingTokenShareBps / 100.0).ToString("0.0", inv)}% Share)",
            $"Effizienz: {(p.CompositeHarmonicBpsPer1kThinkingTokens / 100.0).ToString("0.00", inv)} pp / 1k Think-Tok",
            $"Holm p vs Basis: {holmText} · Loops/Trunc: {p.ThinkingLoopCount} / {p.TruncatedInThinkingCount}");
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

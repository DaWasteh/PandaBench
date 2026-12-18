using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PandaBench.App.Themes;
using PandaBench.Core;

namespace PandaBench.App.Views;

public sealed record RulerChartSeries(
    string Label,
    ArchivedRunRecord Record);

public sealed class RulerChartCanvas : Canvas
{
    private static readonly int[] CanonicalTiers = [32_768, 65_536, 131_072, 262_144, 430_080, 524_288, 786_432, 1_048_576];

    private static readonly Color[] SeriesColorsDark =
    [
        (Color)ColorConverter.ConvertFromString("#38BDF8"),
        (Color)ColorConverter.ConvertFromString("#10B981"),
        (Color)ColorConverter.ConvertFromString("#A78BFA"),
        (Color)ColorConverter.ConvertFromString("#FBBF24"),
        (Color)ColorConverter.ConvertFromString("#F472B6"),
        (Color)ColorConverter.ConvertFromString("#2DD4BF"),
        (Color)ColorConverter.ConvertFromString("#FB923C"),
        (Color)ColorConverter.ConvertFromString("#60A5FA")
    ];

    private static readonly Color[] SeriesColorsLight =
    [
        (Color)ColorConverter.ConvertFromString("#0284C7"),
        (Color)ColorConverter.ConvertFromString("#059669"),
        (Color)ColorConverter.ConvertFromString("#4F46E5"),
        (Color)ColorConverter.ConvertFromString("#D97706"),
        (Color)ColorConverter.ConvertFromString("#DB2777"),
        (Color)ColorConverter.ConvertFromString("#0D9488"),
        (Color)ColorConverter.ConvertFromString("#EA580C"),
        (Color)ColorConverter.ConvertFromString("#2563EB")
    ];

    private IReadOnlyList<RulerChartSeries> _series = Array.Empty<RulerChartSeries>();

    public RulerChartCanvas()
    {
        ClipToBounds = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
    }

    public void SetSeries(IReadOnlyList<RulerChartSeries>? series)
    {
        _series = series ?? Array.Empty<RulerChartSeries>();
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
        var elevatedBrush = CreateFrozenBrush(palette.BgElevated);
        var textPrimaryBrush = CreateFrozenBrush(palette.TextPrimary);
        var textSecondaryBrush = CreateFrozenBrush(palette.TextSecondary);
        var borderStrongBrush = CreateFrozenBrush(palette.BorderStrong);
        var gridBrush = CreateFrozenBrush(palette.ChartGrid);
        var amberBrush = CreateFrozenBrush(palette.AccentAmber);

        if (_series.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = "Noch keine RULER 32k–1M Daten für die aktuelle Auswahl vorhanden.",
                Foreground = textSecondaryBrush,
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = Math.Max(120, width - 40)
            };
            emptyText.Measure(new Size(width - 40, height));
            SetLeft(emptyText, Math.Max(12, (width - emptyText.DesiredSize.Width) / 2.0));
            SetTop(emptyText, Math.Max(12, (height - emptyText.DesiredSize.Height) / 2.0));
            Children.Add(emptyText);
            return;
        }

        var seriesPalette = palette.IsDark ? SeriesColorsDark : SeriesColorsLight;
        var legendPanel = BuildLegendPanel(_series, seriesPalette, textPrimaryBrush, textSecondaryBrush, elevatedBrush, borderStrongBrush, width);
        legendPanel.Measure(new Size(Math.Max(120, width - 16), double.PositiveInfinity));
        SetLeft(legendPanel, 8);
        SetTop(legendPanel, 4);
        Children.Add(legendPanel);

        const double padL = 52;
        const double padR = 26;
        const double padB = 34;
        var padT = Math.Max(34, legendPanel.DesiredSize.Height + 14);
        var plotW = Math.Max(40, width - padL - padR);
        var plotH = Math.Max(40, height - padT - padB);

        var logMin = Math.Log2(32_768);
        var logMax = Math.Log2(1_048_576);
        double XFor(int tierTokens) => padL + ((Math.Log2(tierTokens) - logMin) / (logMax - logMin)) * plotW;
        double YFor(long bps) => padT + (1.0 - Math.Clamp(bps, 0L, 10_000L) / 10_000.0) * plotH;

        // Horizontal Y gridlines (0%, 20%, 40%, 60%, 80%, 100%).
        foreach (var bps in new[] { 0L, 2_000L, 4_000L, 6_000L, 8_000L, 10_000L })
        {
            var y = YFor(bps);
            var is80 = bps == 8_000L;
            var hLine = new Line
            {
                X1 = padL,
                Y1 = y,
                X2 = padL + plotW,
                Y2 = y,
                Stroke = is80 ? amberBrush : gridBrush,
                StrokeThickness = is80 ? 1.6 : 1.0
            };
            if (is80)
            {
                hLine.StrokeDashArray = new DoubleCollection { 5, 4 };
            }
            Children.Add(hLine);

            var yLbl = new TextBlock
            {
                Text = is80 ? "80% Eff." : $"{bps / 100}%",
                Foreground = is80 ? amberBrush : textSecondaryBrush,
                FontSize = 10.5,
                FontWeight = is80 ? FontWeights.SemiBold : FontWeights.Normal
            };
            yLbl.Measure(new Size(60, 20));
            SetLeft(yLbl, Math.Max(2, padL - yLbl.DesiredSize.Width - 6));
            SetTop(yLbl, y - yLbl.DesiredSize.Height / 2.0);
            Children.Add(yLbl);
        }

        // Vertical X gridlines for canonical 32k..512k tiers.
        foreach (var tier in CanonicalTiers)
        {
            var x = XFor(tier);
            Children.Add(new Line
            {
                X1 = x,
                Y1 = padT,
                X2 = x,
                Y2 = padT + plotH,
                Stroke = gridBrush,
                StrokeThickness = 1.0
            });

            var xLbl = new TextBlock
            {
                Text = ServerRuntimeInfo.FormatContextSize(tier),
                Foreground = textSecondaryBrush,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            };
            xLbl.Measure(new Size(50, 20));
            SetLeft(xLbl, x - xLbl.DesiredSize.Width / 2.0);
            SetTop(xLbl, padT + plotH + 8);
            Children.Add(xLbl);
        }

        // Plot each series.
        var inv = CultureInfo.InvariantCulture;
        var skipSlotOffset = new Dictionary<int, int>();

        for (var sIdx = 0; sIdx < _series.Count; sIdx++)
        {
            var series = _series[sIdx];
            var rec = series.Record;
            var diag = rec.RulerDiagnostics;
            if (diag is null)
            {
                continue;
            }

            var color = seriesPalette[sIdx % seriesPalette.Length];
            var strokeBrush = CreateFrozenBrush(color);

            // Context ceiling vertical marker.
            var ceilingTokens = diag.EffectiveMaxContextSize;
            if (ceilingTokens is int cTok && cTok > 0)
            {
                var clampedCeiling = Math.Clamp(cTok, 32_768, 1_048_576);
                var cx = XFor(clampedCeiling);
                var ceilingIsModel = IsModelCeiling(diag.ContextCeilingReason, diag.ModelNativeContextSize, diag.ServerContextSize);
                var ceilingLine = new Line
                {
                    X1 = cx,
                    Y1 = padT,
                    X2 = cx,
                    Y2 = padT + plotH,
                    Stroke = strokeBrush,
                    StrokeThickness = 1.4,
                    Opacity = 0.65,
                    StrokeDashArray = new DoubleCollection { 3, 3 },
                    ToolTip = $"{series.Label}\nCeiling: {ServerRuntimeInfo.FormatContextSize(cTok)} ({(ceilingIsModel ? "Modell-Limit" : "Server/VRAM-Cap")})"
                };
                Children.Add(ceilingLine);
            }

            var polyPoints = new List<Point>();
            var executedPoints = new List<(RulerTierStats Tier, Point Pos)>();

            foreach (var tierTokens in CanonicalTiers)
            {
                var stat = diag.Tiers.FirstOrDefault(t => t.TierTokens == tierTokens);
                if (stat is null || (stat.ExecutedCount == 0 && stat.SkippedContextLimitCount == 0))
                {
                    continue;
                }

                var x = XFor(tierTokens);
                if (stat.ExecutedCount > 0)
                {
                    var y = YFor(stat.MeanScoreBps);
                    var pt = new Point(x, y);
                    polyPoints.Add(pt);
                    executedPoints.Add((stat, pt));
                }
                else
                {
                    // Skipped tier: distinguish Model-Limit vs Server/VRAM-Cap.
                    var skipKind = DetermineTierSkipKind(rec, diag, tierTokens);
                    var slotIndex = skipSlotOffset.GetValueOrDefault(tierTokens);
                    skipSlotOffset[tierTokens] = slotIndex + 1;

                    var badgeY = Math.Max(padT + 12, padT + plotH - 10 - slotIndex * 14);
                    var badgeShape = CreateSkipMarker(skipKind == SkipKind.ModelLimit, x, badgeY, surfaceBrush, strokeBrush);
                    var skipTip = BuildSkippedTooltip(series.Label, diag, tierTokens, stat, skipKind);
                    badgeShape.ToolTip = skipTip;
                    Children.Add(badgeShape);

                    var skipHit = new Ellipse
                    {
                        Width = 20,
                        Height = 20,
                        Fill = Brushes.Transparent,
                        ToolTip = skipTip
                    };
                    SetLeft(skipHit, x - 10);
                    SetTop(skipHit, badgeY - 10);
                    Children.Add(skipHit);
                }
            }

            if (polyPoints.Count >= 2)
            {
                var splineGeom = ChartGeometryHelper.CreateMonotoneSplineGeometry(polyPoints, padT, padT + plotH);
                if (sIdx == 0)
                {
                    var areaGeom = ChartGeometryHelper.CreateMonotoneAreaGeometry(polyPoints, padT + plotH, padT, padT + plotH);
                    var areaFill = new LinearGradientBrush(
                        Color.FromArgb(46, color.R, color.G, color.B),
                        Color.FromArgb(4, color.R, color.G, color.B),
                        90);
                    areaFill.Freeze();
                    Children.Add(new System.Windows.Shapes.Path
                    {
                        Data = areaGeom,
                        Fill = areaFill
                    });
                }

                Children.Add(new System.Windows.Shapes.Path
                {
                    Data = splineGeom,
                    Stroke = strokeBrush,
                    StrokeThickness = 2.5,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                });
            }

            foreach (var (stat, pt) in executedPoints)
            {
                var dot = new Ellipse
                {
                    Width = 9,
                    Height = 9,
                    Fill = strokeBrush,
                    Stroke = surfaceBrush,
                    StrokeThickness = 1.6
                };
                SetLeft(dot, pt.X - 4.5);
                SetTop(dot, pt.Y - 4.5);
                Children.Add(dot);

                var hitTarget = new Ellipse
                {
                    Width = 20,
                    Height = 20,
                    Fill = Brushes.Transparent,
                    ToolTip = BuildTierTooltip(series.Label, rec, diag, stat, inv)
                };
                SetLeft(hitTarget, pt.X - 10);
                SetTop(hitTarget, pt.Y - 10);
                Children.Add(hitTarget);
            }
        }
    }

    private static WrapPanel BuildLegendPanel(
        IReadOnlyList<RulerChartSeries> series,
        Color[] seriesPalette,
        Brush textPrimaryBrush,
        Brush textSecondaryBrush,
        Brush elevatedBrush,
        Brush borderStrongBrush,
        double totalWidth)
    {
        var panel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            MaxWidth = Math.Max(120, totalWidth - 16)
        };

        for (var i = 0; i < series.Count; i++)
        {
            var s = series[i];
            var dotBrush = CreateFrozenBrush(seriesPalette[i % seriesPalette.Length]);
            var effK = s.Record.RulerDiagnostics?.EffectiveContextK ?? 0;

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 10, 3)
            };
            row.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = dotBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            });
            row.Children.Add(new TextBlock
            {
                Text = $"{s.Label} ({effK}k)",
                Foreground = textPrimaryBrush,
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            });
            panel.Children.Add(row);
        }

        // Shape key badge for Model-Limit vs Server/VRAM-Cap.
        var shapeKey = new Border
        {
            Background = elevatedBrush,
            BorderBrush = borderStrongBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 4),
            Child = new TextBlock
            {
                Text = "● Gemessen   ◇ Modell-Limit   △ Server/VRAM-Cap",
                Foreground = textSecondaryBrush,
                FontSize = 10.5
            }
        };
        panel.Children.Add(shapeKey);

        return panel;
    }

    private enum SkipKind
    {
        ModelLimit,
        ServerLimit
    }

    private static SkipKind DetermineTierSkipKind(ArchivedRunRecord rec, RulerDiagnosticsSummary diag, int tierTokens)
    {
        var tierStr = tierTokens.ToString(CultureInfo.InvariantCulture);
        var tierItems = rec.Items.Where(i =>
            string.Equals(i.PillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase)
            && string.Equals(i.Tier, tierStr, StringComparison.OrdinalIgnoreCase)).ToList();

        if (tierItems.Any(i => string.Equals(i.Status, "SkippedModelContextLimit", StringComparison.OrdinalIgnoreCase)))
        {
            return SkipKind.ModelLimit;
        }

        if (tierItems.Any(i => string.Equals(i.Status, "SkippedServerContextLimit", StringComparison.OrdinalIgnoreCase)))
        {
            return SkipKind.ServerLimit;
        }

        if (diag.ModelNativeContextSize is int mMax && tierTokens > mMax)
        {
            return SkipKind.ModelLimit;
        }

        return IsModelCeiling(diag.ContextCeilingReason, diag.ModelNativeContextSize, diag.ServerContextSize)
            ? SkipKind.ModelLimit
            : SkipKind.ServerLimit;
    }

    private static bool IsModelCeiling(string? reason, int? modelNativeCtx, int? serverCtx)
    {
        if (string.Equals(reason, "model_native_limit", StringComparison.OrdinalIgnoreCase)
            || string.Equals(reason, "model_only", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (modelNativeCtx is int m && serverCtx is int s)
        {
            return m < s;
        }

        return false;
    }

    private static Polygon CreateSkipMarker(bool isModelLimit, double cx, double cy, Brush fill, Brush stroke)
    {
        var points = isModelLimit
            ? new PointCollection
            {
                new Point(cx, cy - 6),
                new Point(cx + 6, cy),
                new Point(cx, cy + 6),
                new Point(cx - 6, cy)
            }
            : new PointCollection
            {
                new Point(cx, cy - 6),
                new Point(cx + 6, cy + 5),
                new Point(cx - 6, cy + 5)
            };

        return new Polygon
        {
            Points = points,
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = 2.0
        };
    }

    private static string BuildTierTooltip(
        string label,
        ArchivedRunRecord rec,
        RulerDiagnosticsSummary diag,
        RulerTierStats stat,
        CultureInfo inv)
    {
        var lines = new List<string>
        {
            $"{label} @ {stat.Label}",
            $"Score: {(stat.MeanScoreBps / 100.0).ToString("0.00", inv)}% ({stat.ExecutedCount} ausgef., {stat.SkippedContextLimitCount} skip)",
            $"MK-NIAH: {(stat.MkNiahBps / 100.0).ToString("0.0", inv)}% · MV-HOP: {(stat.MvHopBps / 100.0).ToString("0.0", inv)}%",
            $"FREQ-AGG: {(stat.FreqAggBps / 100.0).ToString("0.0", inv)}% · QA-SYNTH: {(stat.QaSynthBps / 100.0).ToString("0.0", inv)}%"
        };
        if (stat.MeanPrefillTokPerSec is > 0 || stat.MeanGenTokPerSec is > 0)
        {
            var p = stat.MeanPrefillTokPerSec is > 0 ? stat.MeanPrefillTokPerSec.Value.ToString("0.0", inv) : "—";
            var g = stat.MeanGenTokPerSec is > 0 ? stat.MeanGenTokPerSec.Value.ToString("0.0", inv) : "—";
            lines.Add($"Speed: Prefill {p} tok/s · Gen {g} tok/s");
        }

        lines.Add($"Ceiling: Aktiv {ServerRuntimeInfo.FormatContextSize(diag.ServerContextSize ?? rec.ServerContextSize)} / Modell-Max {ServerRuntimeInfo.FormatContextSize(diag.ModelNativeContextSize ?? rec.ModelNativeContextSize)}");
        return string.Join("\n", lines);
    }

    private static string BuildSkippedTooltip(
        string label,
        RulerDiagnosticsSummary diag,
        int tierTokens,
        RulerTierStats stat,
        SkipKind skipKind)
    {
        var tierLbl = ServerRuntimeInfo.FormatContextSize(tierTokens);
        var kindText = skipKind == SkipKind.ModelLimit
            ? $"Modell-Limit (n_ctx_train = {ServerRuntimeInfo.FormatContextSize(diag.ModelNativeContextSize)})"
            : $"Server/VRAM-Cap (Aktiv n_ctx = {ServerRuntimeInfo.FormatContextSize(diag.ServerContextSize)})";
        return $"{label} @ {tierLbl}\nÜbersprungen durch Anti-OOM Gate ({stat.SkippedContextLimitCount} Tasks)\nGrund: {kindText}";
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PandaBench.App.Themes;
using PandaBench.Core;

namespace PandaBench.App.Views;

public sealed class PairedDiffChartCanvas : Canvas
{
    private PairedComparisonResult? _comparison;

    public PairedDiffChartCanvas()
    {
        ClipToBounds = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
    }

    public void SetComparison(PairedComparisonResult? comparison)
    {
        _comparison = comparison;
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
        if (width < 120 || height < 80)
        {
            return;
        }

        var palette = ThemeManager.CurrentPalette;
        var textPrimary = CreateFrozenBrush(palette.TextPrimary);
        var textSecondary = CreateFrozenBrush(palette.TextSecondary);
        var textMuted = CreateFrozenBrush(palette.TextMuted);
        var emerald = CreateFrozenBrush(palette.AccentEmerald);
        var emeraldText = CreateFrozenBrush(palette.AccentEmeraldText);
        var rose = CreateFrozenBrush(palette.AccentRose);
        var roseText = CreateFrozenBrush(palette.AccentRoseText);
        var violetText = CreateFrozenBrush(palette.AccentVioletText);
        var tieFill = CreateFrozenBrush(Color.FromArgb(85, palette.TextMuted.R, palette.TextMuted.G, palette.TextMuted.B));
        var rowSubtle = CreateFrozenBrush(Color.FromArgb(40, palette.BorderStrong.R, palette.BorderStrong.G, palette.BorderStrong.B));
        var borderStrong = CreateFrozenBrush(palette.BorderStrong);

        if (_comparison is null || _comparison.PillarComparisons.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "Mindestens zwei Läufe im Archiv wählen, um das Butterfly-Delta-Diagramm anzuzeigen.",
                Foreground = textSecondary,
                FontSize = 12.5,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = Math.Max(140, width - 40)
            };
            empty.Measure(new Size(width - 40, height));
            SetLeft(empty, Math.Max(12, (width - empty.DesiredSize.Width) / 2.0));
            SetTop(empty, Math.Max(12, (height - empty.DesiredSize.Height) / 2.0));
            Children.Add(empty);
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        var rows = _comparison.PillarComparisons;

        const double padL = 172;
        const double padT = 26;
        const double padB = 10;
        const double gapBetweenPanels = 28;
        const double wtlLabelW = 66;
        const double padR = 12;

        var usableW = Math.Max(160, width - padL - padR - gapBetweenPanels - wtlLabelW);
        var butterflyW = usableW * 0.62;
        var wtlW = Math.Max(70, usableW - butterflyW);

        var butterflyLeft = padL;
        var midX = butterflyLeft + butterflyW / 2.0;
        var wtlLeft = butterflyLeft + butterflyW + gapBetweenPanels;

        // Top headers
        AddHeaderLabel(midX - 6, 4, "← B besser (pp)", roseText, HorizontalAlignment.Right);
        AddHeaderLabel(midX + 6, 4, "A besser (+) →", emeraldText, HorizontalAlignment.Left);
        AddHeaderLabel(wtlLeft, 4, "Wins A / Tie / Wins B", textSecondary, HorizontalAlignment.Left);

        var rowH = Math.Max(22, (height - padT - padB) / Math.Max(1, rows.Count));
        var barH = Math.Clamp(rowH * 0.56, 12, 20);
        var maxAbsBps = Math.Max(1500L, rows.Max(r => Math.Abs(r.MeanDiffBps)));
        var halfButterflyW = Math.Max(20, butterflyW / 2.0 - 44);

        // Zero centerline
        Children.Add(new Line
        {
            X1 = midX,
            Y1 = padT - 2,
            X2 = midX,
            Y2 = height - padB,
            Stroke = borderStrong,
            StrokeThickness = 1.4
        });

        for (var i = 0; i < rows.Count; i++)
        {
            var pc = rows[i];
            var rowTop = padT + i * rowH;
            var barTop = rowTop + (rowH - barH) / 2.0;

            if (i % 2 == 1)
            {
                var band = new Rectangle
                {
                    Width = Math.Max(10, width - 16),
                    Height = rowH,
                    RadiusX = 4,
                    RadiusY = 4,
                    Fill = rowSubtle
                };
                SetLeft(band, 8);
                SetTop(band, rowTop);
                Children.Add(band);
            }

            var isSig = pc.SharedItems > 0 && pc.HolmAdjustedPValueBps <= 500;
            var tip = string.Join("\n",
                $"{pc.DisplayName} (N = {pc.SharedItems}, Exkl. Ctx-Skip = {pc.ExcludedSkippedItems})",
                $"Konfiguration A: {(pc.MeanScoreABps / 100.0).ToString("0.00", inv)}% vs B: {(pc.MeanScoreBBps / 100.0).ToString("0.00", inv)}%",
                $"Differenz (A − B): {(pc.MeanDiffBps / 100.0).ToString("+0.00;-0.00;0.00", inv)} pp",
                $"Wins A / Tie / Wins B: {pc.WinsA} / {pc.Ties} / {pc.WinsB}",
                $"Cliff's δ: {(pc.CliffsDeltaBps / 10_000.0).ToString("+0.000;-0.000;0.000", inv)} ({pc.CliffsMagnitude})",
                $"Sign p: {(pc.ExactSignPValueBps / 10_000.0).ToString("0.0000", inv)} · Holm p: {(pc.HolmAdjustedPValueBps / 10_000.0).ToString("0.0000", inv)}{(isSig ? " ★ Signifikant" : "")}");

            // Pillar label
            var nameLbl = new TextBlock
            {
                Text = isSig ? $"{pc.DisplayName} ★" : pc.DisplayName,
                Foreground = isSig ? violetText : textPrimary,
                FontSize = 11.5,
                FontWeight = isSig ? FontWeights.Bold : FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = padL - 18,
                ToolTip = tip
            };
            nameLbl.Measure(new Size(padL - 18, rowH));
            SetLeft(nameLbl, Math.Max(10, padL - nameLbl.DesiredSize.Width - 10));
            SetTop(nameLbl, rowTop + (rowH - nameLbl.DesiredSize.Height) / 2.0);
            Children.Add(nameLbl);

            // Butterfly diverging bar
            var magW = (Math.Abs(pc.MeanDiffBps) / (double)maxAbsBps) * halfButterflyW;
            var clampedBarW = pc.MeanDiffBps == 0 ? 3.0 : Math.Max(4.0, magW);
            var isPos = pc.MeanDiffBps > 0;
            var barLeft = pc.MeanDiffBps == 0 ? midX - 1.5 : (isPos ? midX : midX - clampedBarW);
            var barFill = pc.MeanDiffBps == 0 ? textMuted : (isPos ? emerald : rose);

            var deltaRect = new Rectangle
            {
                Width = clampedBarW,
                Height = barH,
                RadiusX = 3,
                RadiusY = 3,
                Fill = barFill,
                ToolTip = tip
            };
            SetLeft(deltaRect, barLeft);
            SetTop(deltaRect, barTop);
            Children.Add(deltaRect);

            var deltaText = $"{(pc.MeanDiffBps / 100.0).ToString("+0.0;-0.0;0.0", inv)} pp";
            var deltaLbl = new TextBlock
            {
                Text = deltaText,
                Foreground = pc.MeanDiffBps == 0 ? textSecondary : (isPos ? emeraldText : roseText),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                ToolTip = tip
            };
            deltaLbl.Measure(new Size(80, rowH));
            SetLeft(deltaLbl, isPos ? barLeft + clampedBarW + 5 : barLeft - deltaLbl.DesiredSize.Width - 5);
            SetTop(deltaLbl, rowTop + (rowH - deltaLbl.DesiredSize.Height) / 2.0);
            Children.Add(deltaLbl);

            // Stacked Win / Tie / Loss bar
            var totalN = Math.Max(1, pc.WinsA + pc.Ties + pc.WinsB);
            var wA = (pc.WinsA / (double)totalN) * wtlW;
            var wT = (pc.Ties / (double)totalN) * wtlW;
            var wB = Math.Max(0, wtlW - wA - wT);

            var curX = wtlLeft;
            if (pc.WinsA > 0 && wA > 0.5)
            {
                var rA = new Rectangle { Width = wA, Height = barH, RadiusX = 2, RadiusY = 2, Fill = emerald, ToolTip = tip };
                SetLeft(rA, curX);
                SetTop(rA, barTop);
                Children.Add(rA);
            }
            curX += wA;

            if (pc.Ties > 0 && wT > 0.5)
            {
                var rT = new Rectangle { Width = wT, Height = barH, Fill = tieFill, ToolTip = tip };
                SetLeft(rT, curX);
                SetTop(rT, barTop);
                Children.Add(rT);
            }
            curX += wT;

            if (pc.WinsB > 0 && wB > 0.5)
            {
                var rB = new Rectangle { Width = wB, Height = barH, RadiusX = 2, RadiusY = 2, Fill = rose, ToolTip = tip };
                SetLeft(rB, curX);
                SetTop(rB, barTop);
                Children.Add(rB);
            }

            var wtlLbl = new TextBlock
            {
                Text = $"{pc.WinsA} / {pc.Ties} / {pc.WinsB}",
                Foreground = textSecondary,
                FontSize = 10.5,
                ToolTip = tip
            };
            wtlLbl.Measure(new Size(wtlLabelW, rowH));
            SetLeft(wtlLbl, wtlLeft + wtlW + 8);
            SetTop(wtlLbl, rowTop + (rowH - wtlLbl.DesiredSize.Height) / 2.0);
            Children.Add(wtlLbl);
        }
    }

    private void AddHeaderLabel(double anchorX, double top, string text, Brush foreground, HorizontalAlignment align)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = foreground,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold
        };
        tb.Measure(new Size(220, 22));
        var left = align == HorizontalAlignment.Right ? anchorX - tb.DesiredSize.Width : anchorX;
        SetLeft(tb, left);
        SetTop(tb, top);
        Children.Add(tb);
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}

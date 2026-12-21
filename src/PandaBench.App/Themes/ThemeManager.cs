using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PandaBench.Core;

namespace PandaBench.App.Themes;

public sealed class ThemePalette
{
    public required bool IsDark { get; init; }
    public required Color BgCanvas { get; init; }
    public required Color BgSurface { get; init; }
    public required Color BgElevated { get; init; }
    public required Color BgInput { get; init; }
    public required Color BgSubtle { get; init; }
    public required Color BgHover { get; init; }
    public required Color BgSelected { get; init; }
    public required Color BorderSubtle { get; init; }
    public required Color BorderStrong { get; init; }
    public required Color TextPrimary { get; init; }
    public required Color TextSecondary { get; init; }
    public required Color TextMuted { get; init; }
    public required Color AccentEmerald { get; init; }
    public required Color AccentEmeraldHover { get; init; }
    public required Color AccentEmeraldPressed { get; init; }
    public required Color AccentEmeraldForeground { get; init; }
    public required Color AccentEmeraldSoft { get; init; }
    public required Color AccentEmeraldText { get; init; }
    public required Color AccentViolet { get; init; }
    public required Color AccentVioletSoft { get; init; }
    public required Color AccentVioletText { get; init; }
    public required Color AccentSky { get; init; }
    public required Color AccentSkySoft { get; init; }
    public required Color AccentSkyText { get; init; }
    public required Color AccentAmber { get; init; }
    public required Color AccentAmberSoft { get; init; }
    public required Color AccentAmberText { get; init; }
    public required Color AccentDanger { get; init; }
    public required Color AccentDangerHover { get; init; }
    public required Color AccentDangerSoft { get; init; }
    public required Color AccentDangerText { get; init; }
    public required Color AccentRose { get; init; }
    public required Color AccentRoseSoft { get; init; }
    public required Color AccentRoseText { get; init; }
    public required Color AccentCyan { get; init; }
    public required Color AccentCyanSoft { get; init; }
    public required Color AccentCyanText { get; init; }
    public required Color ChartGrid { get; init; }
    public required Color ChartThinkBar { get; init; }
}

public static class ThemeManager
{
    private const string PersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static event EventHandler? ThemeChanged;

    public static ThemePreference CurrentPreference { get; private set; } = ThemePreference.System;
    public static bool IsDarkActive { get; private set; } = true;

    public static readonly ThemePalette DarkPalette = new()
    {
        IsDark = true,
        BgCanvas = ColorFromHex("#090D16"),
        BgSurface = ColorFromHex("#111827"),
        BgElevated = ColorFromHex("#182235"),
        BgInput = ColorFromHex("#0D1422"),
        BgSubtle = ColorFromHex("#141D2E"),
        BgHover = ColorFromHex("#22304A"),
        BgSelected = ColorFromHex("#263E63"),
        BorderSubtle = ColorFromHex("#233047"),
        BorderStrong = ColorFromHex("#384C70"),
        TextPrimary = ColorFromHex("#F1F5F9"),
        TextSecondary = ColorFromHex("#A3B3C9"),
        TextMuted = ColorFromHex("#7F91AB"),
        AccentEmerald = ColorFromHex("#10B981"),
        AccentEmeraldHover = ColorFromHex("#34D399"),
        AccentEmeraldPressed = ColorFromHex("#059669"),
        AccentEmeraldForeground = ColorFromHex("#031D15"),
        AccentEmeraldSoft = ColorFromHex("#0F2D27"),
        AccentEmeraldText = ColorFromHex("#34D399"),
        AccentViolet = ColorFromHex("#818CF8"),
        AccentVioletSoft = ColorFromHex("#1E2246"),
        AccentVioletText = ColorFromHex("#A5B4FC"),
        AccentSky = ColorFromHex("#38BDF8"),
        AccentSkySoft = ColorFromHex("#10283E"),
        AccentSkyText = ColorFromHex("#38BDF8"),
        AccentAmber = ColorFromHex("#FBBF24"),
        AccentAmberSoft = ColorFromHex("#33250F"),
        AccentAmberText = ColorFromHex("#FCD34D"),
        AccentDanger = ColorFromHex("#EF4444"),
        AccentDangerHover = ColorFromHex("#F87171"),
        AccentDangerSoft = ColorFromHex("#38171E"),
        AccentDangerText = ColorFromHex("#FCA5A5"),
        AccentRose = ColorFromHex("#F43F5E"),
        AccentRoseSoft = ColorFromHex("#3B1525"),
        AccentRoseText = ColorFromHex("#FDA4AF"),
        AccentCyan = ColorFromHex("#06B6D4"),
        AccentCyanSoft = ColorFromHex("#0B2D38"),
        AccentCyanText = ColorFromHex("#22D3EE"),
        ChartGrid = Color.FromArgb(46, 148, 163, 184),
        ChartThinkBar = Color.FromArgb(56, 129, 140, 248)
    };

    public static readonly ThemePalette LightPalette = new()
    {
        IsDark = false,
        BgCanvas = ColorFromHex("#F1F5F9"),
        BgSurface = ColorFromHex("#FFFFFF"),
        BgElevated = ColorFromHex("#E8EEF6"),
        BgInput = ColorFromHex("#FFFFFF"),
        BgSubtle = ColorFromHex("#F8FAFC"),
        BgHover = ColorFromHex("#DCE6F2"),
        BgSelected = ColorFromHex("#DBEAFE"),
        BorderSubtle = ColorFromHex("#CBD5E1"),
        BorderStrong = ColorFromHex("#94A3B8"),
        TextPrimary = ColorFromHex("#0F172A"),
        TextSecondary = ColorFromHex("#475569"),
        TextMuted = ColorFromHex("#64748B"),
        AccentEmerald = ColorFromHex("#059669"),
        AccentEmeraldHover = ColorFromHex("#047857"),
        AccentEmeraldPressed = ColorFromHex("#065F46"),
        AccentEmeraldForeground = ColorFromHex("#FFFFFF"),
        AccentEmeraldSoft = ColorFromHex("#D1FAE5"),
        AccentEmeraldText = ColorFromHex("#065F46"),
        AccentViolet = ColorFromHex("#4F46E5"),
        AccentVioletSoft = ColorFromHex("#E0E7FF"),
        AccentVioletText = ColorFromHex("#3730A3"),
        AccentSky = ColorFromHex("#0284C7"),
        AccentSkySoft = ColorFromHex("#E0F2FE"),
        AccentSkyText = ColorFromHex("#075985"),
        AccentAmber = ColorFromHex("#D97706"),
        AccentAmberSoft = ColorFromHex("#FEF3C7"),
        AccentAmberText = ColorFromHex("#92400E"),
        AccentDanger = ColorFromHex("#DC2626"),
        AccentDangerHover = ColorFromHex("#B91C1C"),
        AccentDangerSoft = ColorFromHex("#FEE2E2"),
        AccentDangerText = ColorFromHex("#991B1B"),
        AccentRose = ColorFromHex("#E11D48"),
        AccentRoseSoft = ColorFromHex("#FFE4E6"),
        AccentRoseText = ColorFromHex("#9F1239"),
        AccentCyan = ColorFromHex("#0891B2"),
        AccentCyanSoft = ColorFromHex("#CFFAFE"),
        AccentCyanText = ColorFromHex("#155E75"),
        ChartGrid = Color.FromArgb(46, 71, 85, 105),
        ChartThinkBar = Color.FromArgb(48, 79, 70, 229)
    };

    public static ThemePalette CurrentPalette { get; private set; } = DarkPalette;

    public static bool ResolveIsDark(ThemePreference preference) => preference switch
    {
        ThemePreference.Dunkel => true,
        ThemePreference.Hell => false,
        _ => ReadSystemPrefersDark()
    };

    public static void ApplyTheme(ThemePreference preference)
    {
        CurrentPreference = preference;
        IsDarkActive = ResolveIsDark(preference);
        var palette = IsDarkActive ? DarkPalette : LightPalette;
        CurrentPalette = palette;

        var resources = Application.Current?.Resources;
        if (resources is not null)
        {
            SetBrush(resources, "BgCanvasBrush", palette.BgCanvas);
            SetBrush(resources, "BgSurfaceBrush", palette.BgSurface);
            SetBrush(resources, "BgElevatedBrush", palette.BgElevated);
            SetBrush(resources, "BgInputBrush", palette.BgInput);
            SetBrush(resources, "BgSubtleBrush", palette.BgSubtle);
            SetBrush(resources, "BgHoverBrush", palette.BgHover);
            SetBrush(resources, "BgSelectedBrush", palette.BgSelected);
            SetBrush(resources, "BorderSubtleBrush", palette.BorderSubtle);
            SetBrush(resources, "BorderStrongBrush", palette.BorderStrong);
            SetBrush(resources, "TextPrimaryBrush", palette.TextPrimary);
            SetBrush(resources, "TextSecondaryBrush", palette.TextSecondary);
            SetBrush(resources, "TextMutedBrush", palette.TextMuted);
            SetBrush(resources, "AccentEmeraldBrush", palette.AccentEmerald);
            SetBrush(resources, "AccentEmeraldHoverBrush", palette.AccentEmeraldHover);
            SetBrush(resources, "AccentEmeraldPressedBrush", palette.AccentEmeraldPressed);
            SetBrush(resources, "AccentEmeraldForegroundBrush", palette.AccentEmeraldForeground);
            SetBrush(resources, "AccentEmeraldSoftBrush", palette.AccentEmeraldSoft);
            SetBrush(resources, "AccentEmeraldTextBrush", palette.AccentEmeraldText);
            SetBrush(resources, "AccentVioletBrush", palette.AccentViolet);
            SetBrush(resources, "AccentVioletSoftBrush", palette.AccentVioletSoft);
            SetBrush(resources, "AccentVioletTextBrush", palette.AccentVioletText);
            SetBrush(resources, "AccentSkyBrush", palette.AccentSky);
            SetBrush(resources, "AccentSkySoftBrush", palette.AccentSkySoft);
            SetBrush(resources, "AccentSkyTextBrush", palette.AccentSkyText);
            SetBrush(resources, "AccentAmberBrush", palette.AccentAmber);
            SetBrush(resources, "AccentAmberSoftBrush", palette.AccentAmberSoft);
            SetBrush(resources, "AccentAmberTextBrush", palette.AccentAmberText);
            SetBrush(resources, "AccentDangerBrush", palette.AccentDanger);
            SetBrush(resources, "AccentDangerHoverBrush", palette.AccentDangerHover);
            SetBrush(resources, "AccentDangerSoftBrush", palette.AccentDangerSoft);
            SetBrush(resources, "AccentDangerTextBrush", palette.AccentDangerText);
            SetBrush(resources, "AccentRoseBrush", palette.AccentRose);
            SetBrush(resources, "AccentRoseSoftBrush", palette.AccentRoseSoft);
            SetBrush(resources, "AccentRoseTextBrush", palette.AccentRoseText);
            SetBrush(resources, "AccentCyanBrush", palette.AccentCyan);
            SetBrush(resources, "AccentCyanSoftBrush", palette.AccentCyanSoft);
            SetBrush(resources, "AccentCyanTextBrush", palette.AccentCyanText);
        }

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }

    private static bool ReadSystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey);
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int intVal)
            {
                return intVal == 0;
            }
        }
        catch
        {
            // Fall back to dark mode if registry read fails.
        }

        return true;
    }

    private static Color ColorFromHex(string hex)
        => (Color)ColorConverter.ConvertFromString(hex);
}

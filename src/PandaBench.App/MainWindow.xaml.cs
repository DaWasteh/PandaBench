using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PandaBench.App.Interop;
using PandaBench.App.Models;
using PandaBench.App.Themes;
using PandaBench.App.Views;
using PandaBench.Core;

namespace PandaBench.App;

public partial class MainWindow : Window
{
    private static readonly JsonSerializerOptions RunResultJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private const int MaxConsoleChars = 180_000;

    private readonly AppSettingsStore _settingsStore;
    private readonly BenchmarkPathSet _paths;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ConcurrentQueue<ChatStreamDelta> _streamQueue = new();
    private readonly DispatcherTimer _streamFlushTimer;
    private readonly StringBuilder _consoleBuilder = new();

    private readonly ObservableCollection<LiveTaskRow> _liveTaskRows = [];
    private readonly List<PillarItemResult> _liveCompletedItems = [];
    private readonly ObservableCollection<LeaderboardRow> _leaderboardRows = [];
    private readonly ObservableCollection<ReasoningEfficiencyRow> _reasoningEffRows = [];
    private readonly ObservableCollection<PillarPairRow> _pairPillarRows = [];
    private readonly ObservableCollection<PairedItemDiffRow> _pairItemDiffRows = [];
    private readonly ObservableCollection<SelectableModelItem> _campaignModels = [];
    private readonly ObservableCollection<SelectableRuntimeItem> _campaignRuntimes = [];
    private readonly ObservableCollection<CampaignMatrixRow> _campaignMatrixRows = [];
    private readonly Dictionary<int, CampaignMatrixRow> _campaignRowsByIndex = new();

    private readonly Dictionary<string, BenchmarkRunResult> _inMemoryRunsByRecordId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BenchmarkRunResult> _loadedDiskRunsByRecordId = new(StringComparer.OrdinalIgnoreCase);

    private List<ArchivedRunRecord> _archiveRecords = [];
    private List<ServerModelInfo> _loadedServerModels = [];
    private ServerRuntimeInfo? _probedRuntime;
    private ToolchainInventory? _toolchain;
    private CancellationTokenSource? _manualAbortCts;

    private IntPtr _hIconSmall;
    private IntPtr _hIconBig;
    private bool _isInitializing = true;
    private bool _isRunning;
    private bool _isCampaignRunning;
    private volatile bool _stopAfterCurrentRun;
    private bool _consoleInThinkingBlock;
    private bool _defaultScopeAutoInitialized;
    private int _activeRunExpectedTotalItems;
    private int _activeRunCompletedCount;

    public MainWindow(AppSettingsStore settingsStore, AppSettings initialSettings)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        ArgumentNullException.ThrowIfNull(initialSettings);

        _paths = ResolvePathsSafe();

        InitializeComponent();

        LiveTasksDataGrid.ItemsSource = _liveTaskRows;
        ArchiveLeaderboardDataGrid.ItemsSource = _leaderboardRows;
        ReasoningEfficiencyDataGrid.ItemsSource = _reasoningEffRows;
        PairPillarDataGrid.ItemsSource = _pairPillarRows;
        PairItemDiffDataGrid.ItemsSource = _pairItemDiffRows;
        CampaignModelsItemsControl.ItemsSource = _campaignModels;
        CampaignRuntimesItemsControl.ItemsSource = _campaignRuntimes;
        CampaignMatrixDataGrid.ItemsSource = _campaignMatrixRows;

        _streamFlushTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(40)
        };
        _streamFlushTimer.Tick += StreamFlushTimer_Tick;

        PopulateStaticComboBoxes();
        AutoTunerUrlTextBox.TextChanged += (_, _) =>
        {
            if (!_isInitializing && !_updatingAutoTunerUrl)
            {
                _autoTunerUrlEdited = !string.Equals(
                    AutoTunerUrlTextBox.Text.Trim(),
                    _autoTunerPrefilledUrl,
                    StringComparison.OrdinalIgnoreCase);
            }
        };
        ApplySettingsToUi(initialSettings);
        _isInitializing = false;

        ThemeManager.ThemeChanged += OnThemeManagerThemeChanged;
        SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        Loaded += MainWindow_Loaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            (_hIconSmall, _hIconBig) = NativeIconHelper.ApplyWindowIcons(hwnd);
            NativeIconHelper.ApplyImmersiveDarkTitleBar(hwnd, ThemeManager.IsDarkActive);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        SaveSettingsSafe();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeManagerThemeChanged;
        SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;

        _streamFlushTimer.Stop();
        _shutdownCts.Cancel();

        if (_hIconSmall != IntPtr.Zero)
        {
            NativeIconHelper.DestroyIcon(_hIconSmall);
            _hIconSmall = IntPtr.Zero;
        }

        if (_hIconBig != IntPtr.Zero)
        {
            NativeIconHelper.DestroyIcon(_hIconBig);
            _hIconBig = IntPtr.Zero;
        }

        _manualAbortCts?.Dispose();
        _shutdownCts.Dispose();
        base.OnClosed(e);
    }

    private void OnThemeManagerThemeChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeIconHelper.ApplyImmersiveDarkTitleBar(hwnd, ThemeManager.IsDarkActive);
            }
        });
    }

    private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (ThemeManager.CurrentPreference == ThemePreference.System)
        {
            Dispatcher.BeginInvoke(() => ThemeManager.ApplyTheme(ThemePreference.System));
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var toolchainTask = DiscoverToolchainAsync();
        var archiveTask = ReloadArchiveAsync(autoSelectDefaultScope: true, prefillOverviewFromLatest: true);
        await Task.WhenAll(toolchainTask, archiveTask);
    }

    private static BenchmarkPathSet ResolvePathsSafe()
    {
        try
        {
            return BenchmarkPathResolver.Resolve();
        }
        catch
        {
            var dataRoot = BenchmarkPathResolver.ResolveDataRoot();
            return new BenchmarkPathSet
            {
                AssetRoot = AppContext.BaseDirectory,
                DataRoot = dataRoot,
                RunsRoot = Path.Combine(dataRoot, "Runs"),
                ArchiveRoot = Path.Combine(dataRoot, BenchmarkDefaults.DefaultArchiveFolderName),
                SettingsFile = Path.Combine(dataRoot, "settings.json")
            };
        }
    }

    private void PopulateStaticComboBoxes()
    {
        ProfileComboBox.ItemsSource = new List<ComboOption<SuiteProfileKind>>
        {
            new(SuiteProfileKind.OfficialFull, "Official Full (86)"),
            new(SuiteProfileKind.QuickScreening, "Quick Screening (37)"),
            new(SuiteProfileKind.CodeOnly, "Code Hybrid (16)"),
            new(SuiteProfileKind.RulerOnly, "RULER 32k–512k (24)"),
            new(SuiteProfileKind.BfclOnly, "BFCL Tools (24)"),
            new(SuiteProfileKind.OneShotOnly, "One-Shot Repo (6)"),
            new(SuiteProfileKind.BidiPerturbOnly, "Bidi & Perturbation (16)")
        };

        ReasoningComboBox.ItemsSource = ReasoningLevel.SelectableLevels
            .Select(lvl => new ComboOption<string>(lvl, lvl))
            .ToList();

        ThemeComboBox.ItemsSource = new List<ComboOption<ThemePreference>>
        {
            new(ThemePreference.System, "System"),
            new(ThemePreference.Dunkel, "Dunkel"),
            new(ThemePreference.Hell, "Hell")
        };

        ChartSeriesGroupingComboBox.ItemsSource = new List<ComboOption<string>>
        {
            new("kv_reason", "KV-Cache & Reasoning"),
            new("kv", "Nach KV-Cache"),
            new("reasoning", "Nach Reasoning-Level")
        };
        ChartSeriesGroupingComboBox.SelectedIndex = 0;

        ArchiveGroupByComboBox.ItemsSource = new List<ComboOption<ComparisonGroupBy>>
        {
            new(ComparisonGroupBy.Auto, "Auto (+ Reasoning)"),
            new(ComparisonGroupBy.ModelQuant, "Modell + Quant"),
            new(ComparisonGroupBy.ModelQuantReasoning, "Modell + Quant + Reasoning"),
            new(ComparisonGroupBy.ModelQuantKvCache, "Modell + Quant + KV-Cache"),
            new(ComparisonGroupBy.ModelQuantBackend, "Modell + Quant + Backend"),
            new(ComparisonGroupBy.FullConfiguration, "Vollkonfiguration")
        };
        ArchiveGroupByComboBox.SelectedIndex = 0;

        ArchiveScopeComboBox.ItemsSource = new List<ComboOption<ComparisonScope>>
        {
            new(ComparisonScope.OfficialComparableOnly, "Offiziell vergleichbar"),
            new(ComparisonScope.CompleteRuns, "Vollständige Läufe"),
            new(ComparisonScope.AllRuns, "Alle")
        };
        ArchiveScopeComboBox.SelectedIndex = 1;

        ArchiveAggComboBox.ItemsSource = new List<ComboOption<ComparisonAggregateMode>>
        {
            new(ComparisonAggregateMode.Mean, "Mittelwert"),
            new(ComparisonAggregateMode.Median, "Median"),
            new(ComparisonAggregateMode.BestRun, "Bester Lauf"),
            new(ComparisonAggregateMode.LatestRun, "Neuester Lauf")
        };
        ArchiveAggComboBox.SelectedIndex = 0;

        ArchiveReasonComboBox.ItemsSource = new List<ComboOption<string>>
        {
            new("all", "Alle"),
            new("off", "off"),
            new("minimal", "minimal"),
            new("low", "low"),
            new("medium", "medium"),
            new("high", "high"),
            new("xhigh", "xhigh"),
            new("default", "default")
        };
        ArchiveReasonComboBox.SelectedIndex = 0;

        CampContextCapComboBox.ItemsSource = new List<ComboOption<int?>>
        {
            new(null, "AutoTuner Safe Ctx (kein Zusatz-Deckel)"),
            new(131_072, "128k (131072)"),
            new(262_144, "256k (262144)"),
            new(430_080, "420k (430080)"),
            new(524_288, "512k (524288)")
        };
        CampContextCapComboBox.SelectedIndex = 0;

        RawStatusFilterComboBox.ItemsSource = new List<ComboOption<string>>
        {
            new("all", "Alle"),
            new("passed", "Bestanden"),
            new("failed", "Fehler/Teilweise"),
            new("skipped", "Kontext-Skip")
        };
        RawStatusFilterComboBox.SelectedIndex = 0;
    }

    private void ApplySettingsToUi(AppSettings settings)
    {
        ServerUrlTextBox.Text = string.IsNullOrWhiteSpace(settings.ServerUrl)
            ? BenchmarkDefaults.DefaultServerUrl
            : settings.ServerUrl;

        if (!string.IsNullOrWhiteSpace(settings.LastSelectedModel))
        {
            ModelComboBox.Items.Add(settings.LastSelectedModel);
            ModelComboBox.Text = settings.LastSelectedModel;
        }

        var profile = ParseSuiteProfileKey(settings.SuiteProfile);
        SelectComboOption(ProfileComboBox, profile);

        var reason = ReasoningLevel.Normalize(settings.ReasoningEffort);
        SelectComboOption(ReasoningComboBox, reason);

        SelectComboOption(ThemeComboBox, settings.Theme);

        // Reasoning Sweep Checkboxes
        var sweepLevels = ReasoningLevel.ParseSweepCsv(settings.ReasoningSweepCsv);
        var activeSweepSet = (sweepLevels.Count > 0 ? sweepLevels : ReasoningLevel.DefaultSweepLevels)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        OptReasonOffCheck.IsChecked = activeSweepSet.Contains("off");
        OptReasonMinimalCheck.IsChecked = activeSweepSet.Contains("minimal");
        OptReasonLowCheck.IsChecked = activeSweepSet.Contains("low");
        OptReasonMediumCheck.IsChecked = activeSweepSet.Contains("medium");
        OptReasonHighCheck.IsChecked = activeSweepSet.Contains("high");
        OptReasonXHighCheck.IsChecked = activeSweepSet.Contains("xhigh");

        OptReasoningBudgetTextBox.Text = settings.ReasoningBudgetTokens.HasValue
            ? settings.ReasoningBudgetTokens.Value.ToString(CultureInfo.InvariantCulture)
            : string.Empty;

        OptSeedTextBox.Text = settings.Seed.ToString(CultureInfo.InvariantCulture);
        OptMaxTokensTextBox.Text = settings.MaxTokens.ToString(CultureInfo.InvariantCulture);
        OptTimeoutTextBox.Text = settings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        OptHeadroomTextBox.Text = settings.RulerHeadroomTokens.ToString(CultureInfo.InvariantCulture);
        OptLoopGuardCheck.IsChecked = settings.AbortOnLoop;
        OptReasoningLoopGuardCheck.IsChecked = settings.AbortOnReasoningLoop;
        OptApiKeyTextBox.Text = settings.ServerApiKey ?? string.Empty;

        _updatingAutoTunerUrl = true;
        AutoTunerUrlTextBox.Text = settings.AutoTunerUrl ?? string.Empty;
        _autoTunerPrefilledUrl = AutoTunerUrlTextBox.Text.Trim();
        _autoTunerUrlEdited = false;
        _updatingAutoTunerUrl = false;
        AutoTunerTokenTextBox.Text = settings.AutoTunerToken ?? string.Empty;

        if (settings.MaxContextCapTokens is int cap)
        {
            SelectComboOption(CampContextCapComboBox, (int?)cap);
        }

        if (!string.IsNullOrWhiteSpace(settings.KvSweepCsv))
        {
            var kvSet = settings.KvSweepCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            CampKvDefaultCheck.IsChecked = kvSet.Contains("default");
            CampKvF16Check.IsChecked = kvSet.Contains("f16");
            CampKvQ8Check.IsChecked = kvSet.Contains("q8_0");
            CampKvQ4Check.IsChecked = kvSet.Contains("q4_0");
        }
    }

    private AppSettings CaptureSettingsFromUi()
    {
        var current = _settingsStore.Load();

        var inv = CultureInfo.InvariantCulture;
        var seed = int.TryParse(OptSeedTextBox.Text.Trim(), NumberStyles.Integer, inv, out var parsedSeed)
            ? parsedSeed
            : current.Seed;
        var maxTok = int.TryParse(OptMaxTokensTextBox.Text.Trim(), NumberStyles.Integer, inv, out var parsedMaxTok) && parsedMaxTok != 0
            ? parsedMaxTok
            : current.MaxTokens;
        var timeoutSec = int.TryParse(OptTimeoutTextBox.Text.Trim(), NumberStyles.Integer, inv, out var parsedTimeout) && parsedTimeout > 0
            ? parsedTimeout
            : current.TimeoutSeconds;
        var headroom = int.TryParse(OptHeadroomTextBox.Text.Trim(), NumberStyles.Integer, inv, out var parsedHeadroom) && parsedHeadroom > 0
            ? parsedHeadroom
            : current.RulerHeadroomTokens;

        int? budget = null;
        if (int.TryParse(OptReasoningBudgetTextBox.Text.Trim(), NumberStyles.Integer, inv, out var parsedBudget) && parsedBudget >= 0)
        {
            budget = parsedBudget;
        }

        var theme = GetSelectedComboValue(ThemeComboBox, current.Theme);
        var profile = GetSelectedComboValue(ProfileComboBox, SuiteProfileKind.OfficialFull);
        var reason = GetSelectedComboValue(ReasoningComboBox, "default");
        var sweepCsv = string.Join(",", CollectCheckedOptionReasoningSweepLevels());
        var kvCsv = string.Join(",", CollectCheckedCampaignKvModes());
        var ctxCap = GetSelectedComboValue<int?>(CampContextCapComboBox, null);

        var modelText = ModelComboBox.Text?.Trim();

        return new AppSettings
        {
            SchemaVersion = AppSettings.CurrentSchemaVersion,
            Theme = theme,
            ServerUrl = string.IsNullOrWhiteSpace(ServerUrlTextBox.Text) ? BenchmarkDefaults.DefaultServerUrl : ServerUrlTextBox.Text.Trim(),
            SuiteProfile = ToSuiteProfileKey(profile),
            MaxTokens = maxTok,
            TimeoutSeconds = timeoutSec,
            Seed = seed,
            ReasoningEffort = ReasoningLevel.Normalize(reason),
            ReasoningBudgetTokens = budget,
            ReasoningSweepCsv = string.IsNullOrWhiteSpace(sweepCsv) ? null : sweepCsv,
            MaxContextCapTokens = ctxCap,
            KvSweepCsv = string.IsNullOrWhiteSpace(kvCsv) ? null : kvCsv,
            AbortOnLoop = OptLoopGuardCheck.IsChecked == true,
            AbortOnReasoningLoop = OptReasoningLoopGuardCheck.IsChecked == true,
            RulerHeadroomTokens = headroom,
            ServerApiKey = string.IsNullOrWhiteSpace(OptApiKeyTextBox.Text) ? null : OptApiKeyTextBox.Text.Trim(),
            AutoTunerUrl = string.IsNullOrWhiteSpace(AutoTunerUrlTextBox.Text) ? null : AutoTunerUrlTextBox.Text.Trim(),
            AutoTunerToken = string.IsNullOrWhiteSpace(AutoTunerTokenTextBox.Text) ? null : AutoTunerTokenTextBox.Text.Trim(),
            LastSelectedModel = string.IsNullOrWhiteSpace(modelText) ? current.LastSelectedModel : modelText
        };
    }

    private void SaveSettingsSafe()
    {
        if (_isInitializing)
        {
            return;
        }

        try
        {
            _settingsStore.TrySave(CaptureSettingsFromUi());
        }
        catch
        {
            // Best-effort settings save only.
        }
    }

    private async Task DiscoverToolchainAsync()
    {
        try
        {
            var inv = await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: _shutdownCts.Token);
            _toolchain = inv;

            var checks = new (string Name, ToolProbeResult Probe)[]
            {
                ("Python", inv.Python),
                ("Node", inv.Node),
                (".NET", inv.DotNet),
                ("Rust", inv.Rustc),
                ("C++20", inv.Msvc),
                ("Edge", inv.Browser),
                ("Lean4", inv.Lean)
            };

            var okCount = checks.Count(c => c.Probe.Available);
            var tipLines = checks.Select(c =>
                $"{(c.Probe.Available ? "✓" : "✗")} {c.Name}: {(c.Probe.Available ? (c.Probe.Version ?? c.Probe.Path ?? "OK") : c.Probe.Diagnostic)}");
            if (inv.Lake.Available)
            {
                tipLines = tipLines.Append($"✓ Lake: {inv.Lake.Version ?? inv.Lake.Path ?? "OK"}");
            }

            ToolchainPillText.Text = $"Toolchain: {okCount}/{checks.Length} OK";
            ToolchainPill.ToolTip = string.Join("\n", tipLines);

            if (okCount == checks.Length)
            {
                ToolchainDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentEmeraldBrush");
                ToolchainPill.SetResourceReference(Border.BorderBrushProperty, "AccentEmeraldBrush");
            }
            else
            {
                ToolchainDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentAmberBrush");
                ToolchainPill.SetResourceReference(Border.BorderBrushProperty, "AccentAmberBrush");
            }
        }
        catch (OperationCanceledException)
        {
            // Window closed during discovery.
        }
        catch (Exception ex)
        {
            ToolchainPillText.Text = "Toolchain: Fehler";
            ToolchainPill.ToolTip = ex.Message;
            ToolchainDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentDangerBrush");
        }
    }

    private async Task ReloadArchiveAsync(
        bool autoSelectDefaultScope = false,
        bool prefillOverviewFromLatest = false,
        string? selectRecordId = null)
    {
        try
        {
            var records = await Task.Run(() =>
            {
                var warnings = new List<string>();
                return ArchiveStore.LoadAll(_paths, warnings).ToList();
            }, _shutdownCts.Token);

            _archiveRecords = records;

            if (autoSelectDefaultScope && !_defaultScopeAutoInitialized)
            {
                _defaultScopeAutoInitialized = true;
                var smartScope = ResolveSmartDefaultScope(records);
                _isInitializing = true;
                SelectComboOption(ArchiveScopeComboBox, smartScope);
                _isInitializing = false;
            }

            RefreshLeaderboard();
            RefreshChartFocusSelectors();
            RefreshPairSelectors();
            RefreshRawRunSelector(selectRecordId);

            if (prefillOverviewFromLatest && !_isRunning)
            {
                var target = !string.IsNullOrWhiteSpace(selectRecordId)
                    ? records.FirstOrDefault(r => string.Equals(r.RecordId, selectRecordId, StringComparison.OrdinalIgnoreCase))
                    : records.FirstOrDefault();

                if (target is not null)
                {
                    await DisplayArchivedRunInOverviewAsync(target);
                    RunStatusTextBlock.Text = $"Bereit — {records.Count} archivierte Läufe geladen (Vorschau: {target.ModelFamily} {target.Quant} [{target.EffectiveReasoningLevel}]).";
                }
                else
                {
                    RunStatusTextBlock.Text = "Bereit — noch keine archivierten Läufe vorhanden.";
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore shutdown cancellation.
        }
        catch (Exception ex)
        {
            RunStatusTextBlock.Text = $"Archiv-Fehler: {ex.Message}";
        }
    }

    private static ComparisonScope ResolveSmartDefaultScope(IReadOnlyList<ArchivedRunRecord> records)
    {
        if (records.Any(r => !r.IsHistoricalImport && r.IsOfficialComparable))
        {
            return ComparisonScope.OfficialComparableOnly;
        }

        if (records.Any(r => !r.IsHistoricalImport && r.IsComplete))
        {
            return ComparisonScope.CompleteRuns;
        }

        return ComparisonScope.AllRuns;
    }

    private async void LoadModelsButton_Click(object sender, RoutedEventArgs e)
    {
        var serverUrl = ServerUrlTextBox.Text.Trim();
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            MessageBox.Show(this, "Bitte eine gültige HTTP/HTTPS Server-URL eingeben.", "Ungültige URL", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var apiKey = string.IsNullOrWhiteSpace(OptApiKeyTextBox.Text) ? null : OptApiKeyTextBox.Text.Trim();
        LoadModelsButton.IsEnabled = false;
        RunStatusTextBlock.Text = $"Frage Modelle & Runtime von {serverUrl} ab...";

        try
        {
            var (entries, runtime) = await Task.Run(async () =>
            {
                using var client = new LlamaCppClient(BenchmarkDefaults.ModelListTimeout, apiKey: apiKey);
                using var probe = new ServerRuntimeProbe(apiKey: apiKey);
                var modelsTask = client.GetModelEntriesAsync(serverUrl, _shutdownCts.Token);
                var runtimeTask = probe.ProbeAsync(serverUrl, inspectLocalProcess: true, cancellationToken: _shutdownCts.Token);
                await Task.WhenAll(modelsTask, runtimeTask).ConfigureAwait(false);
                return (modelsTask.Result.ToList(), runtimeTask.Result);
            }, _shutdownCts.Token);

            _loadedServerModels = entries;
            _probedRuntime = runtime;

            var previousText = ModelComboBox.Text?.Trim() ?? string.Empty;
            ModelComboBox.Items.Clear();
            foreach (var entry in entries)
            {
                ModelComboBox.Items.Add(entry.Id);
            }

            if (!string.IsNullOrWhiteSpace(previousText)
                && entries.Any(m => string.Equals(m.Id, previousText, StringComparison.OrdinalIgnoreCase)))
            {
                ModelComboBox.Text = previousText;
            }
            else if (entries.Count > 0)
            {
                ModelComboBox.SelectedIndex = 0;
                ModelComboBox.Text = entries[0].Id;
            }

            UpdateRuntimeContextBadge(runtime, entries.FirstOrDefault(m => string.Equals(m.Id, ModelComboBox.Text, StringComparison.OrdinalIgnoreCase)));
            SaveSettingsSafe();
            RunStatusTextBlock.Text = $"{entries.Count} Modell(e) geladen · {runtime.DisplayLabel} · {runtime.FormatContextSummary()}";
        }
        catch (Exception ex)
        {
            RunStatusTextBlock.Text = $"Fehler beim Laden der Modelle: {ex.Message}";
            MessageBox.Show(this, $"Modelle konnten nicht von '{serverUrl}' geladen werden:\n\n{ex.Message}", "Verbindungsfehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            LoadModelsButton.IsEnabled = true;
        }
    }

    private void UpdateRuntimeContextBadge(ServerRuntimeInfo? runtime, ServerModelInfo? modelInfo)
    {
        if (runtime is null && modelInfo is null)
        {
            RuntimeContextBadgeText.Text = "Aktiv — / Max —";
            RuntimeContextBadge.ToolTip = "Noch keine Server-Runtime abgefragt.";
            return;
        }

        var serverCtx = runtime?.ContextSize ?? modelInfo?.ContextSize;
        var modelMax = runtime?.EffectiveModelMaxContextSize ?? modelInfo?.TrainContextSize;
        var backend = runtime is not null && runtime.HasKnownBackend
            ? RuntimeKeys.DisplayBackend(runtime.Backend)
            : null;
        var kv = runtime?.KvCacheDisplay;

        var parts = new List<string>
        {
            $"Aktiv {ServerRuntimeInfo.FormatContextSize(serverCtx)} / Max {ServerRuntimeInfo.FormatContextSize(modelMax)}"
        };
        if (!string.IsNullOrWhiteSpace(backend)) parts.Add(backend);
        if (!string.IsNullOrWhiteSpace(kv)) parts.Add(kv);

        RuntimeContextBadgeText.Text = string.Join(" · ", parts);
        RuntimeContextBadge.ToolTip = runtime?.Summary() ?? RuntimeContextBadgeText.Text;
    }

    private void ProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            SaveSettingsSafe();
        }
    }

    private void ReasoningComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            SaveSettingsSafe();
        }
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        var pref = GetSelectedComboValue(ThemeComboBox, ThemePreference.System);
        ThemeManager.ApplyTheme(pref);
        SaveSettingsSafe();
    }

    private void StopAfterRunCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        _stopAfterCurrentRun = StopAfterRunCheckBox.IsChecked == true;
    }

    private void AbortRunButton_Click(object sender, RoutedEventArgs e)
    {
        _manualAbortCts?.Cancel();
        AbortRunButton.IsEnabled = false;
        RunStatusTextBlock.Text = "Abbruch angefordert — beende laufende Anfrage...";
    }

    private async void StartBenchmarkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            return;
        }

        if (!TryBuildBenchmarkOptions(requireModel: true, out var options, out var error) || options is null)
        {
            MessageBox.Show(this, error ?? "Ungültige Optionen.", "Eingabe prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveSettingsSafe();
        await ExecuteBenchmarkAsync(options, isReasoningSweep: false, sweepLevels: null);
    }

    private async void StartReasoningSweepButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            return;
        }

        var levels = CollectCheckedOptionReasoningSweepLevels();
        if (levels.Count == 0)
        {
            MessageBox.Show(this, "Bitte mindestens eine Reasoning-Sweep-Stufe unter 'Optionen' auswählen.", "Keine Sweep-Stufe", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryBuildBenchmarkOptions(requireModel: true, out var options, out var error) || options is null)
        {
            MessageBox.Show(this, error ?? "Ungültige Optionen.", "Eingabe prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveSettingsSafe();
        await ExecuteBenchmarkAsync(options, isReasoningSweep: true, sweepLevels: levels);
    }

    private async Task ExecuteBenchmarkAsync(
        BenchmarkOptions options,
        bool isReasoningSweep,
        IReadOnlyList<string>? sweepLevels)
    {
        SetRunningState(isRunning: true, isCampaign: false);
        _stopAfterCurrentRun = StopAfterRunCheckBox.IsChecked == true;
        _manualAbortCts?.Dispose();
        _manualAbortCts = new CancellationTokenSource();

        PrepareLiveRunUi(options, isReasoningSweep ? Math.Max(1, sweepLevels?.Count ?? 1) : 1);
        _streamFlushTimer.Start();

        var streamProgress = new QueuedProgress<ChatStreamDelta>(_streamQueue);
        var effectiveReasoningHint = ReasoningLevel.Normalize(options.ReasoningEffort);

        try
        {
            IReadOnlyList<BenchmarkRunResult> results = await Task.Run(async () =>
            {
                void OnProgress(string msg)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        RunStatusTextBlock.Text = msg;
                        AppendConsoleLine($"[STATUS] {msg}");
                    });
                }

                void OnItemCompleted(PillarItemResult item)
                {
                    Dispatcher.BeginInvoke(() => HandleLiveItemCompleted(item, effectiveReasoningHint));
                }

                if (isReasoningSweep && sweepLevels is not null)
                {
                    return await BenchmarkRunner.RunReasoningSweepAsync(
                        options,
                        sweepLevels,
                        () => _stopAfterCurrentRun,
                        OnProgress,
                        streamProgress,
                        OnItemCompleted,
                        _shutdownCts.Token,
                        _manualAbortCts.Token).ConfigureAwait(false);
                }

                return await BenchmarkRunner.RunWithRepeatsAsync(
                    options,
                    () => _stopAfterCurrentRun,
                    OnProgress,
                    streamProgress,
                    OnItemCompleted,
                    _shutdownCts.Token,
                    _manualAbortCts.Token).ConfigureAwait(false);
            }, _shutdownCts.Token);

            FlushStreamQueue();

            foreach (var r in results)
            {
                _inMemoryRunsByRecordId[r.RecordId] = r;
            }

            var latest = results.LastOrDefault();
            if (latest is not null)
            {
                DisplayFullRunInOverview(latest, isArchivePreview: false);
                RunProgressBar.Value = 100;
                RunStatusTextBlock.Text = latest.IsComplete
                    ? $"Abgeschlossen: {latest.ModelIdentity.DisplayLabel} [{latest.EffectiveReasoningLevel}] · Harmonic {LiveTaskRow.FormatPct(latest.CompositeHarmonicBps)}"
                    : $"Beendet (unvollständig): {latest.ModelIdentity.DisplayLabel} · Harmonic {LiveTaskRow.FormatPct(latest.CompositeHarmonicBps)}";
            }
            else
            {
                RunStatusTextBlock.Text = "Lauf abgebrochen bevor Ergebnisse vorlagen.";
            }

            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false, selectRecordId: latest?.RecordId);
        }
        catch (OperationCanceledException)
        {
            RunStatusTextBlock.Text = "Lauf abgebrochen.";
        }
        catch (Exception ex)
        {
            FlushStreamQueue();
            AppendConsoleLine($"\n[FEHLER] {ex.Message}\n");
            RunStatusTextBlock.Text = $"Fehler: {ex.Message}";
            MessageBox.Show(this, $"Benchmark-Fehler:\n\n{ex.Message}", "Benchmark fehlgeschlagen", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _streamFlushTimer.Stop();
            FlushStreamQueue();
            SetRunningState(isRunning: false, isCampaign: false);
        }
    }

    private void PrepareLiveRunUi(BenchmarkOptions options, int multiplier)
    {
        _liveTaskRows.Clear();
        _liveCompletedItems.Clear();
        _activeRunCompletedCount = 0;

        var perRunExpected = EstimateExpectedTaskCount(options);
        _activeRunExpectedTotalItems = Math.Max(1, perRunExpected * Math.Max(1, options.Repeats) * Math.Max(1, multiplier));

        RunProgressBar.Value = 0;
        RunStatusTextBlock.Text = $"Starte {options.Model} ({options.SuiteProfile})...";
        ActiveRunContextLabel.Text = $"Live: {options.Model} · {options.SuiteProfile} · Reasoning: {options.ReasoningEffort}";

        _consoleBuilder.Clear();
        _consoleInThinkingBlock = false;
        while (_streamQueue.TryDequeue(out _)) { }
        LiveStreamConsoleTextBox.Clear();

        ResetKpiCards("Läuft...");
    }

    private static int EstimateExpectedTaskCount(BenchmarkOptions options)
    {
        var tierCount = Math.Max(1, options.RulerTiers.Count);
        var quickTierCount = Math.Max(1, options.QuickRulerTiers.Count);
        return options.SuiteProfile switch
        {
            SuiteProfileKind.OfficialFull => 16 + tierCount * 4 + 24 + 6 + 16,
            SuiteProfileKind.QuickScreening => 6 + quickTierCount * 4 + 8 + 3 + 8,
            SuiteProfileKind.CodeOnly => 16,
            SuiteProfileKind.RulerOnly => tierCount * 4,
            SuiteProfileKind.BfclOnly => 24,
            SuiteProfileKind.OneShotOnly => 6,
            SuiteProfileKind.BidiPerturbOnly => 16,
            _ => 86
        };
    }

    private void HandleLiveItemCompleted(PillarItemResult item, string reasoningHint)
    {
        _liveCompletedItems.Add(item);
        _liveTaskRows.Add(LiveTaskRow.FromPillarItem(item, reasoningHint));

        _activeRunCompletedCount++;
        var pct = Math.Min(99.0, (_activeRunCompletedCount / (double)Math.Max(1, _activeRunExpectedTotalItems)) * 100.0);
        RunProgressBar.Value = pct;

        if (_liveTaskRows.Count > 0)
        {
            LiveTasksDataGrid.ScrollIntoView(_liveTaskRows[^1]);
        }

        UpdateLivePartialKpis(_liveCompletedItems, reasoningHint);
    }

    private void UpdateLivePartialKpis(IReadOnlyList<PillarItemResult> items, string reasoningHint)
    {
        var inv = CultureInfo.InvariantCulture;
        long PillarAvg(string pid)
        {
            var exec = items.Where(i => string.Equals(i.PillarId, pid, StringComparison.OrdinalIgnoreCase) && !i.SkippedDueToContextLimit).ToList();
            return exec.Count > 0 ? FixedPointStats.RoundDivToEven(exec.Sum(i => i.ScoreBps), exec.Count) : 0L;
        }

        var codeItems = items.Where(i => string.Equals(i.PillarId, PillarId.CodeHybrid, StringComparison.OrdinalIgnoreCase)).ToList();
        var rulerItems = items.Where(i => string.Equals(i.PillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase)).ToList();
        var bfclItems = items.Where(i => string.Equals(i.PillarId, PillarId.BfclTools, StringComparison.OrdinalIgnoreCase)).ToList();
        var oneshotItems = items.Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase)).ToList();
        var bidiItems = items.Where(i => string.Equals(i.PillarId, PillarId.BidiPerturb, StringComparison.OrdinalIgnoreCase)).ToList();

        var activeScores = new List<long>();
        if (codeItems.Count > 0)
        {
            var s = PillarAvg(PillarId.CodeHybrid);
            activeScores.Add(s);
            KpiCodeValue.Text = LiveTaskRow.FormatPct(s);
            KpiCodeSub.Text = $"{codeItems.Count(i => i.Passed)}/{codeItems.Count} bestanden · Compiled {codeItems.Count(i => i.Compiled)}/{codeItems.Count}";
        }

        if (rulerItems.Count > 0)
        {
            var s = PillarAvg(PillarId.RulerCtx);
            activeScores.Add(s);
            KpiRulerValue.Text = LiveTaskRow.FormatPct(s);
            KpiRulerSub.Text = $"{rulerItems.Count(i => !i.SkippedDueToContextLimit)} ausgef. · {rulerItems.Count(i => i.SkippedDueToContextLimit)} Ctx-Skip";
        }

        if (bfclItems.Count > 0)
        {
            var s = PillarAvg(PillarId.BfclTools);
            activeScores.Add(s);
            KpiBfclValue.Text = LiveTaskRow.FormatPct(s);
            KpiBfclSub.Text = $"{bfclItems.Count(i => i.Passed)}/{bfclItems.Count} bestanden";
        }

        if (oneshotItems.Count > 0)
        {
            var s = PillarAvg(PillarId.OneShotRepo);
            activeScores.Add(s);
            KpiOneShotValue.Text = LiveTaskRow.FormatPct(s);
            KpiOneShotSub.Text = $"{oneshotItems.Count(i => i.Passed)}/{oneshotItems.Count} bestanden · Neg.-Gates {oneshotItems.Count(i => i.NegativeConstraintViolated)}";
        }

        if (bidiItems.Count > 0)
        {
            var outcomes = bidiItems.Select(i => new QuartetOutcome(
                BidiPerturbEvaluator.ParseTierNumber(i.Tier),
                i.Metadata.TryGetValue("fwdPass", out var f) && f == "true",
                i.Metadata.TryGetValue("invPass", out var v) && v == "true",
                i.Metadata.TryGetValue("cfPass", out var c) && c == "true",
                i.Metadata.TryGetValue("isoPass", out var s2) && s2 == "true")).ToList();
            var s = ScoringKernel.ScoreQuartetPillar(outcomes);
            activeScores.Add(s);
            KpiBidiValue.Text = LiveTaskRow.FormatPct(s);
            KpiBidiSub.Text = $"Fwd {(ScoringKernel.CanonicalForwardBps(outcomes) / 100.0).ToString("0.0", inv)}% · TrueFlip {(ScoringKernel.CondFlipSensitivityBps(outcomes) / 100.0).ToString("0.0", inv)}% · FFlip {(ScoringKernel.CondFalseFlipRateBps(outcomes) / 100.0).ToString("0.0", inv)}%";
        }

        if (activeScores.Count > 0)
        {
            var harm = ScoringKernel.HarmonicCompositeBps(activeScores);
            var arith = ScoringKernel.ArithmeticCompositeBps(activeScores);
            KpiCompositeValue.Text = LiveTaskRow.FormatPct(harm);
            KpiCompositeSub.Text = $"Arithm. {LiveTaskRow.FormatPct(arith)} · Laufend ({items.Count} Items)";
        }

        var executed = items.Where(i => !i.SkippedDueToContextLimit).ToList();
        if (executed.Count > 0)
        {
            var thinkSum = executed.Sum(i => (long)i.EstimatedThinkingTokens);
            var ansSum = executed.Sum(i => (long)i.EstimatedAnswerTokens);
            var meanThink = FixedPointStats.RoundDivToEven(thinkSum, executed.Count);
            var share = (thinkSum + ansSum) > 0
                ? FixedPointStats.RoundDivToEven(10_000L * thinkSum, thinkSum + ansSum)
                : 0L;
            var genVals = executed.Where(i => i.GenTokPerSec is > 0).Select(i => i.GenTokPerSec!.Value).ToList();
            var genStr = genVals.Count > 0 ? $"{genVals.Average().ToString("0.0", inv)} tok/s" : "—";
            KpiRuntimeValue.Text = reasoningHint;
            KpiRuntimeSub.Text = $"{meanThink.ToString("N0", inv)} Think-Tok/Task · Share {LiveTaskRow.FormatPct(share)} · {genStr}";
        }
    }

    private void ResetKpiCards(string placeholder)
    {
        KpiCompositeValue.Text = placeholder;
        KpiCompositeSub.Text = "Arithm. — · Pass 95% CI [—]";
        KpiCodeValue.Text = "—";
        KpiCodeSub.Text = "Pass@1 — / Pass@2 — · Comp —";
        KpiRulerValue.Text = "—";
        KpiRulerSub.Text = "100k+ — · Eff. — · Knee —";
        KpiBfclValue.Text = "—";
        KpiBfclSub.Text = "Nat — / Fallb — · Abst —";
        KpiOneShotValue.Text = "—";
        KpiOneShotSub.Text = "Clean — · Neg.-Gates —";
        KpiBidiValue.Text = "—";
        KpiBidiSub.Text = "Canon — · TrueFlip — · FFlip —";
        KpiRuntimeValue.Text = "—";
        KpiRuntimeSub.Text = "Think-Tok — · Share — · KV —";
    }

    private void DisplayFullRunInOverview(BenchmarkRunResult run, bool isArchivePreview)
    {
        var inv = CultureInfo.InvariantCulture;
        var statusTag = isArchivePreview ? "Archiv" : (run.IsOfficialComparable ? "Offiziell" : (run.IsComplete ? "Vollständig" : "Unvollständig"));

        KpiCompositeValue.Text = LiveTaskRow.FormatPct(run.CompositeHarmonicBps);
        KpiCompositeSub.Text = $"Arithm. {LiveTaskRow.FormatPct(run.CompositeArithmeticBps)} · Pass 95% CI [{(run.CompositeWilsonLowerBps / 100.0).ToString("0.0", inv)}–{(run.CompositeWilsonUpperBps / 100.0).ToString("0.0", inv)}%] · {statusTag}";

        if (run.Pillars.TryGetValue(PillarId.CodeHybrid, out var codeP))
        {
            KpiCodeValue.Text = LiveTaskRow.FormatPct(codeP.ScoreBps);
            var cd = run.CodeDiagnostics;
            KpiCodeSub.Text = cd is not null
                ? $"Pass@1 {(cd.PassAt1Bps / 100.0).ToString("0.0", inv)}% / Pass@2 {(cd.PassAt2Bps / 100.0).ToString("0.0", inv)}% · Compiled {cd.CompiledCount}/{cd.TotalItems}"
                : $"{codeP.PassedItems}/{codeP.ExecutedItems} bestanden";
        }
        else
        {
            KpiCodeValue.Text = "—";
            KpiCodeSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.RulerCtx, out var rulerP))
        {
            KpiRulerValue.Text = LiveTaskRow.FormatPct(rulerP.ScoreBps);
            var rd = run.RulerDiagnostics;
            KpiRulerSub.Text = rd is not null
                ? $"100k+ {(rd.Working100kPlusBps / 100.0).ToString("0.0", inv)}% · Eff. {rd.EffectiveContextK}k · Knee {(rd.DegradationKneeK > 0 ? $"{rd.DegradationKneeK}k" : "keins")}"
                : $"{rulerP.ExecutedItems} ausgef. · {rulerP.SkippedItems} Skip";
        }
        else
        {
            KpiRulerValue.Text = "—";
            KpiRulerSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.BfclTools, out var bfclP))
        {
            KpiBfclValue.Text = LiveTaskRow.FormatPct(bfclP.ScoreBps);
            var bd = run.BfclDiagnostics;
            KpiBfclSub.Text = bd is not null
                ? $"Nat {bd.NativeToolCallItems} / Fallb {bd.TextFallbackToolCallItems} · Abst {bd.AbstentionPassCount}/{bd.AbstentionTotalCount}"
                : $"{bfclP.PassedItems}/{bfclP.ExecutedItems} bestanden";
        }
        else
        {
            KpiBfclValue.Text = "—";
            KpiBfclSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.OneShotRepo, out var oneP))
        {
            KpiOneShotValue.Text = LiveTaskRow.FormatPct(oneP.ScoreBps);
            var od = run.OneShotDiagnostics;
            KpiOneShotSub.Text = od is not null
                ? $"Clean {od.CleanPassCount}/{od.TotalItems} · Neg.-Gates {od.NegativeConstraintViolationCount}"
                : $"{oneP.PassedItems}/{oneP.ExecutedItems} bestanden";
        }
        else
        {
            KpiOneShotValue.Text = "—";
            KpiOneShotSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.BidiPerturb, out var bidiP))
        {
            KpiBidiValue.Text = LiveTaskRow.FormatPct(bidiP.ScoreBps);
            var bd = run.BidiPerturbDiagnostics;
            KpiBidiSub.Text = bd is not null
                ? $"Fwd {(bd.CanonicalForwardBps / 100.0).ToString("0.0", inv)}% · Flip {(bd.CondFlipSensitivityBps / 100.0).ToString("0.0", inv)}% · FFlip {(bd.CondFalseFlipRateBps / 100.0).ToString("0.0", inv)}%"
                : $"{bidiP.PassedItems}/{bidiP.ExecutedItems} Quartette";
        }
        else
        {
            KpiBidiValue.Text = "—";
            KpiBidiSub.Text = "Nicht im Profil enthalten";
        }

        var genVals = run.AllItemsSorted.Where(i => !i.SkippedDueToContextLimit && i.GenTokPerSec is > 0).Select(i => i.GenTokPerSec!.Value).ToList();
        var genText = genVals.Count > 0 ? $"{genVals.Average().ToString("0.0", inv)} tok/s" : "— tok/s";
        var ra = run.ReasoningAnalytics;
        KpiRuntimeValue.Text = run.EffectiveReasoningLevel;
        KpiRuntimeSub.Text = $"{ra.MeanThinkingTokensPerItem.ToString("N0", inv)} Think-Tok/Task · Share {(ra.ThinkingTokenShareBps / 100.0).ToString("0.0", inv)}% · KV {run.ServerMetadata.KvCacheKey} · {RuntimeKeys.DisplayBackend(run.ServerMetadata.Backend)} · {genText}";

        _liveTaskRows.Clear();
        foreach (var item in run.AllItemsSorted)
        {
            _liveTaskRows.Add(LiveTaskRow.FromPillarItem(item, run.EffectiveReasoningLevel));
        }

        ActiveRunContextLabel.Text = $"{(isArchivePreview ? "Archiv: " : "")}{run.ModelIdentity.DisplayLabel} · [{run.EffectiveReasoningLevel}] · KV {run.ServerMetadata.KvCacheKey} · {run.ServerMetadata.FormatContextSummary()}";
        UpdateSubBreakdowns(run);
    }

    private async Task DisplayArchivedRunInOverviewAsync(ArchivedRunRecord rec)
    {
        var fullRun = await ResolveFullRunAsync(rec);
        if (fullRun is not null)
        {
            DisplayFullRunInOverview(fullRun, isArchivePreview: true);
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        var statusTag = rec.IsOfficialComparable ? "Offiziell (Archiv)" : (rec.IsComplete ? "Vollständig (Archiv)" : "Unvollständig (Archiv)");
        KpiCompositeValue.Text = LiveTaskRow.FormatPct(rec.CompositeHarmonicBps);
        KpiCompositeSub.Text = $"Arithm. {LiveTaskRow.FormatPct(rec.CompositeArithmeticBps)} · Pass 95% CI [{(rec.CompositeWilsonLowerBps / 100.0).ToString("0.0", inv)}–{(rec.CompositeWilsonUpperBps / 100.0).ToString("0.0", inv)}%] · {statusTag}";

        if (rec.PillarScores.TryGetValue(PillarId.CodeHybrid, out var codeP))
        {
            KpiCodeValue.Text = LiveTaskRow.FormatPct(codeP.ScoreBps);
            var cd = rec.CodeDiagnostics;
            KpiCodeSub.Text = cd is not null
                ? $"Pass@1 {(cd.PassAt1Bps / 100.0).ToString("0.0", inv)}% / Pass@2 {(cd.PassAt2Bps / 100.0).ToString("0.0", inv)}% · Compiled {cd.CompiledCount}/{cd.TotalItems}"
                : $"{codeP.PassedItems}/{codeP.ExecutedItems} bestanden";
        }
        else
        {
            KpiCodeValue.Text = "—";
            KpiCodeSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.RulerCtx, out var rulerP))
        {
            KpiRulerValue.Text = LiveTaskRow.FormatPct(rulerP.ScoreBps);
            var rd = rec.RulerDiagnostics;
            KpiRulerSub.Text = rd is not null
                ? $"100k+ {(rd.Working100kPlusBps / 100.0).ToString("0.0", inv)}% · Eff. {rd.EffectiveContextK}k · Knee {(rd.DegradationKneeK > 0 ? $"{rd.DegradationKneeK}k" : "keins")}"
                : $"{rulerP.ExecutedItems} ausgef. · {rulerP.SkippedItems} Skip";
        }
        else
        {
            KpiRulerValue.Text = "—";
            KpiRulerSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.BfclTools, out var bfclP))
        {
            KpiBfclValue.Text = LiveTaskRow.FormatPct(bfclP.ScoreBps);
            var bd = rec.BfclDiagnostics;
            KpiBfclSub.Text = bd is not null
                ? $"Nat {bd.NativeToolCallItems} / Fallb {bd.TextFallbackToolCallItems} · Abst {bd.AbstentionPassCount}/{bd.AbstentionTotalCount}"
                : $"{bfclP.PassedItems}/{bfclP.ExecutedItems} bestanden";
        }
        else
        {
            KpiBfclValue.Text = "—";
            KpiBfclSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.OneShotRepo, out var oneP))
        {
            KpiOneShotValue.Text = LiveTaskRow.FormatPct(oneP.ScoreBps);
            var od = rec.OneShotDiagnostics;
            KpiOneShotSub.Text = od is not null
                ? $"Clean {od.CleanPassCount}/{od.TotalItems} · Neg.-Gates {od.NegativeConstraintViolationCount}"
                : $"{oneP.PassedItems}/{oneP.ExecutedItems} bestanden";
        }
        else
        {
            KpiOneShotValue.Text = "—";
            KpiOneShotSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.BidiPerturb, out var bidiP))
        {
            KpiBidiValue.Text = LiveTaskRow.FormatPct(bidiP.ScoreBps);
            var bd = rec.BidiPerturbDiagnostics;
            KpiBidiSub.Text = bd is not null
                ? $"Fwd {(bd.CanonicalForwardBps / 100.0).ToString("0.0", inv)}% · Flip {(bd.CondFlipSensitivityBps / 100.0).ToString("0.0", inv)}% · FFlip {(bd.CondFalseFlipRateBps / 100.0).ToString("0.0", inv)}%"
                : $"{bidiP.PassedItems}/{bidiP.ExecutedItems} Quartette";
        }
        else
        {
            KpiBidiValue.Text = "—";
            KpiBidiSub.Text = "Nicht enthalten";
        }

        var ra = rec.ReasoningAnalytics;
        var genText = rec.MeanGenTokPerSec is > 0 ? $"{rec.MeanGenTokPerSec.Value.ToString("0.0", inv)} tok/s" : "— tok/s";
        KpiRuntimeValue.Text = rec.EffectiveReasoningLevel;
        KpiRuntimeSub.Text = $"{ra.MeanThinkingTokensPerItem.ToString("N0", inv)} Think-Tok/Task · Share {(ra.ThinkingTokenShareBps / 100.0).ToString("0.0", inv)}% · KV {rec.KvCacheKey} · {RuntimeKeys.DisplayBackend(rec.Backend)} · {genText}";

        _liveTaskRows.Clear();
        foreach (var item in rec.Items)
        {
            _liveTaskRows.Add(LiveTaskRow.FromArchivedItem(item, rec.EffectiveReasoningLevel));
        }

        ActiveRunContextLabel.Text = $"Archiv: {rec.ModelFamily} ({rec.Quant}) · [{rec.EffectiveReasoningLevel}] · KV {rec.KvCacheKey} · Aktiv {ServerRuntimeInfo.FormatContextSize(rec.ServerContextSize)} / Max {ServerRuntimeInfo.FormatContextSize(rec.ModelNativeContextSize)}";
        UpdateSubBreakdowns(rec);
    }

    private void UpdateSubBreakdowns(BenchmarkRunResult run)
        => UpdateSubBreakdownsCore(
            $"{run.ModelIdentity.DisplayLabel} [{run.EffectiveReasoningLevel}]",
            run.CodeDiagnostics,
            run.RulerDiagnostics,
            run.BfclDiagnostics,
            run.OneShotDiagnostics,
            run.BidiPerturbDiagnostics);

    private void UpdateSubBreakdowns(ArchivedRunRecord rec)
        => UpdateSubBreakdownsCore(
            $"{rec.ModelFamily} ({rec.Quant}) [{rec.EffectiveReasoningLevel}]",
            rec.CodeDiagnostics,
            rec.RulerDiagnostics,
            rec.BfclDiagnostics,
            rec.OneShotDiagnostics,
            rec.BidiPerturbDiagnostics);

    private void UpdateSubBreakdownsCore(
        string title,
        CodeHybridDiagnosticsSummary? code,
        RulerDiagnosticsSummary? ruler,
        BfclDiagnosticsSummary? bfcl,
        OneShotDiagnosticsSummary? oneshot,
        BidiPerturbDiagnosticsSummary? bidi)
    {
        var inv = CultureInfo.InvariantCulture;
        SubBreakdownHeaderText.Text = $"Säulen-Detailaufschlüsselung ({title})";

        if (code is not null)
        {
            var langs = code.ByLanguageBps.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}: {(kv.Value / 100.0).ToString("0.0", inv)}%");
            var tiers = code.ByTierBps.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}: {(kv.Value / 100.0).ToString("0.0", inv)}%");
            SubCodeBreakdownText.Text = string.Join("\n",
                $"Pass@1: {(code.PassAt1Bps / 100.0).ToString("0.0", inv)}% · Pass@2: {(code.PassAt2Bps / 100.0).ToString("0.0", inv)}% · Repariert: {code.SelfRepairedCount}",
                $"Sprachen: {(langs.Any() ? string.Join(" · ", langs) : "—")}",
                $"Stufen: {(tiers.Any() ? string.Join(" · ", tiers) : "—")}");
        }
        else
        {
            SubCodeBreakdownText.Text = "Keine Code-Hybrid-Diagnose vorhanden.";
        }

        if (ruler is not null)
        {
            var execTiers = ruler.Tiers.Where(t => t.ExecutedCount > 0).ToList();
            string FamAvg(Func<RulerTierStats, long> sel)
                => execTiers.Count == 0 ? "—" : $"{(FixedPointStats.RoundDivToEven(execTiers.Sum(sel), execTiers.Count) / 100.0).ToString("0.0", inv)}%";

            var qStr = ruler.DepthQuartilesBps is { Length: 4 }
                ? string.Join(" / ", ruler.DepthQuartilesBps.Select(q => $"{(q / 100.0).ToString("0.0", inv)}%"))
                : "—";
            SubRulerBreakdownText.Text = string.Join("\n",
                $"AUCC-6: {(ruler.FullAucc6Bps / 100.0).ToString("0.0", inv)}% · ≤420k: {(ruler.UpTo420kAuccBps / 100.0).ToString("0.0", inv)}% · Within-Ctx: {(ruler.MeasuredWithinCtxAuccBps / 100.0).ToString("0.0", inv)}%",
                $"MK-NIAH: {FamAvg(t => t.MkNiahBps)} · MV-HOP: {FamAvg(t => t.MvHopBps)} · FREQ: {FamAvg(t => t.FreqAggBps)} · QA: {FamAvg(t => t.QaSynthBps)}",
                $"MK-Depth Q1–Q4: [{qStr}] · Kalib.: {ruler.TokenCalibrationMode}");
        }
        else
        {
            SubRulerBreakdownText.Text = "Keine RULER-Diagnose vorhanden.";
        }

        if (bfcl is not null)
        {
            var cats = bfcl.ByCategoryBps.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}: {(kv.Value / 100.0).ToString("0.0", inv)}%");
            SubBfclBreakdownText.Text = string.Join("\n",
                $"Native: {bfcl.NativeToolCallItems} · Fallback: {bfcl.TextFallbackToolCallItems} · Abst.: {bfcl.AbstentionPassCount}/{bfcl.AbstentionTotalCount} · Krit. Verstöße: {bfcl.CriticalInvariantViolations}",
                $"Kategorien: {(cats.Any() ? string.Join(" · ", cats) : "—")}");
        }
        else
        {
            SubBfclBreakdownText.Text = "Keine BFCL-Diagnose vorhanden.";
        }

        if (oneshot is not null)
        {
            var tasks = oneshot.TaskScoresBps.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}: {(kv.Value / 100.0).ToString("0.0", inv)}%");
            SubOneShotBreakdownText.Text = string.Join("\n",
                $"Compiled: {oneshot.CompiledCount}/{oneshot.TotalItems} · Clean Pass: {oneshot.CleanPassCount}/{oneshot.TotalItems} · Neg.-Gates: {oneshot.NegativeConstraintViolationCount}",
                $"Tasks: {(tasks.Any() ? string.Join(" · ", tasks) : "—")}");
        }
        else
        {
            SubOneShotBreakdownText.Text = "Keine One-Shot-Diagnose vorhanden.";
        }

        if (bidi is not null)
        {
            var doms = bidi.ByDomainBps.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key}: {(kv.Value / 100.0).ToString("0.0", inv)}%");
            SubBidiBreakdownText.Text = string.Join("\n",
                $"Canon.Fwd: {(bidi.CanonicalForwardBps / 100.0).ToString("0.0", inv)}% · Cond.Bidi: {(bidi.CondBidirectionalBps / 100.0).ToString("0.0", inv)}% · Full: {bidi.FullPassCount}/{bidi.TotalQuartets}",
                $"TrueFlip: {(bidi.CondFlipSensitivityBps / 100.0).ToString("0.0", inv)}% · Invar: {(bidi.CondInvarianceBps / 100.0).ToString("0.0", inv)}% · FFlip: {(bidi.CondFalseFlipRateBps / 100.0).ToString("0.0", inv)}%",
                $"Domänen: {(doms.Any() ? string.Join(" · ", doms) : "—")}");
        }
        else
        {
            SubBidiBreakdownText.Text = "Keine Bidirectional/Perturbation-Diagnose vorhanden.";
        }
    }

    // ==================== STREAM CONSOLE ====================

    private void StreamFlushTimer_Tick(object? sender, EventArgs e) => FlushStreamQueue();

    private void FlushStreamQueue()
    {
        if (_streamQueue.IsEmpty)
        {
            return;
        }

        var appended = false;
        while (_streamQueue.TryDequeue(out var delta))
        {
            appended = true;
            switch (delta.Kind)
            {
                case ChatStreamDeltaKind.AttemptStart:
                    CloseThinkingTagIfNeeded();
                    _consoleBuilder.AppendLine();
                    _consoleBuilder.AppendLine($"--- [Attempt {delta.AttemptIndex + 1}/{delta.AttemptCount}: {delta.AttemptLabel}] ---");
                    break;

                case ChatStreamDeltaKind.Reasoning:
                    if (!_consoleInThinkingBlock)
                    {
                        _consoleBuilder.Append("<think>\n");
                        _consoleInThinkingBlock = true;
                    }
                    _consoleBuilder.Append(delta.Text);
                    break;

                case ChatStreamDeltaKind.Content:
                    CloseThinkingTagIfNeeded();
                    _consoleBuilder.Append(delta.Text);
                    break;

                case ChatStreamDeltaKind.ToolCall:
                    CloseThinkingTagIfNeeded();
                    _consoleBuilder.Append($"\n[tool_call] {delta.Text}\n");
                    break;

                case ChatStreamDeltaKind.LoopDetected:
                    CloseThinkingTagIfNeeded();
                    _consoleBuilder.Append($"\n[LOOP-SCHUTZ] {delta.Text}\n");
                    break;

                case ChatStreamDeltaKind.ServerCrashRecovery:
                    CloseThinkingTagIfNeeded();
                    _consoleBuilder.Append($"\n[CRASH-RECOVERY] {delta.Text}\n");
                    break;
            }
        }

        if (appended)
        {
            SyncConsoleTextBox();
        }
    }

    private void CloseThinkingTagIfNeeded()
    {
        if (_consoleInThinkingBlock)
        {
            _consoleBuilder.Append("\n</think>\n");
            _consoleInThinkingBlock = false;
        }
    }

    private void AppendConsoleLine(string line)
    {
        CloseThinkingTagIfNeeded();
        _consoleBuilder.AppendLine(line);
        SyncConsoleTextBox();
    }

    private void SyncConsoleTextBox()
    {
        if (_consoleBuilder.Length > MaxConsoleChars)
        {
            var excess = _consoleBuilder.Length - (MaxConsoleChars * 3 / 4);
            _consoleBuilder.Remove(0, excess);
        }

        LiveStreamConsoleTextBox.Text = _consoleBuilder.ToString();
        if (ConsoleAutoScrollCheck.IsChecked == true)
        {
            LiveStreamConsoleTextBox.ScrollToEnd();
        }
    }

    private void ClearConsoleButton_Click(object sender, RoutedEventArgs e)
    {
        _consoleBuilder.Clear();
        _consoleInThinkingBlock = false;
        LiveStreamConsoleTextBox.Clear();
    }

    private void LiveTasksDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LiveTasksDataGrid.SelectedItem is not LiveTaskRow row)
        {
            return;
        }

        SelectRawItemByIds(row.PillarId, row.ItemId);
        MainTabControl.SelectedIndex = 5;
    }

    // ==================== TAB 2: CHARTS & REASONING SCALING ====================

    private void RefreshChartFocusSelectors()
    {
        _isInitializing = true;
        try
        {
            var previousFocus = GetSelectedComboValue<string?>(ChartModelFocusComboBox, null);
            var options = new List<ComboOption<string?>>
            {
                new(null, "Aktiver / Neueste Läufe (Top 6)")
            };

            var modelGroups = _archiveRecords
                .GroupBy(r => string.IsNullOrWhiteSpace(r.ModelGroupKey) ? r.ModelId : r.ModelGroupKey, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Max(r => r.CompositeHarmonicBps))
                .ToList();

            foreach (var g in modelGroups)
            {
                var first = g.First();
                options.Add(new ComboOption<string?>(g.Key, $"{first.ModelFamily} ({first.Quant}) · {g.Count()} Läufe"));
            }

            ChartModelFocusComboBox.ItemsSource = options;
            if (!string.IsNullOrWhiteSpace(previousFocus) && options.Any(o => string.Equals(o.Value, previousFocus, StringComparison.OrdinalIgnoreCase)))
            {
                SelectComboOption(ChartModelFocusComboBox, previousFocus);
            }
            else
            {
                ChartModelFocusComboBox.SelectedIndex = 0;
            }
        }
        finally
        {
            _isInitializing = false;
        }

        RefreshChartsAndCohorts();
    }

    private void ChartFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            RefreshChartsAndCohorts();
        }
    }

    private void RefreshChartsAndCohorts()
    {
        var modelFocus = GetSelectedComboValue<string?>(ChartModelFocusComboBox, null);
        var seriesGrouping = GetSelectedComboValue(ChartSeriesGroupingComboBox, "kv_reason");

        var candidateRecords = string.IsNullOrWhiteSpace(modelFocus)
            ? _archiveRecords
            : _archiveRecords.Where(r => string.Equals(
                string.IsNullOrWhiteSpace(r.ModelGroupKey) ? r.ModelId : r.ModelGroupKey,
                modelFocus,
                StringComparison.OrdinalIgnoreCase)).ToList();

        // Build RULER series.
        var rulerRuns = candidateRecords
            .Where(r => r.RulerDiagnostics is not null)
            .OrderByDescending(r => r.IsComplete)
            .ThenByDescending(r => r.CompletedAt)
            .ToList();

        string SeriesKey(ArchivedRunRecord r) => seriesGrouping switch
        {
            "kv" => $"{(string.IsNullOrWhiteSpace(r.ModelGroupKey) ? r.ModelId : r.ModelGroupKey)}__kv={r.KvCacheKey}",
            "reasoning" => $"{(string.IsNullOrWhiteSpace(r.ModelGroupKey) ? r.ModelId : r.ModelGroupKey)}__reason={ReasoningLevel.Normalize(r.EffectiveReasoningLevel)}",
            _ => $"{(string.IsNullOrWhiteSpace(r.ModelGroupKey) ? r.ModelId : r.ModelGroupKey)}__kv={r.KvCacheKey}__reason={ReasoningLevel.Normalize(r.EffectiveReasoningLevel)}"
        };

        var maxSeries = string.IsNullOrWhiteSpace(modelFocus) ? 5 : 8;
        var selectedSeries = rulerRuns
            .GroupBy(SeriesKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(r => r.IsComplete).ThenByDescending(r => r.CompositeHarmonicBps).ThenByDescending(r => r.CompletedAt).First())
            .Take(maxSeries)
            .Select(r =>
            {
                var label = string.IsNullOrWhiteSpace(modelFocus)
                    ? $"{r.ModelFamily} ({r.Quant}) · {r.KvCacheKey} [{r.EffectiveReasoningLevel}]"
                    : $"{r.KvCacheKey} · [{r.EffectiveReasoningLevel}] · {RuntimeKeys.DisplayBackend(r.Backend)}";
                return new RulerChartSeries(label, r);
            })
            .ToList();

        RulerVectorChart.SetSeries(selectedSeries);

        // Build Reasoning Scaling Cohorts.
        var scopedForCohorts = candidateRecords.Any(r => r.IsComplete && !r.IsHistoricalImport)
            ? candidateRecords.Where(r => r.IsComplete && !r.IsHistoricalImport).ToList()
            : candidateRecords;

        var cohorts = ComparisonReport.BuildReasoningScalingCohorts(scopedForCohorts);
        if (cohorts.Count == 0 && !string.IsNullOrWhiteSpace(modelFocus))
        {
            var allComplete = _archiveRecords.Any(r => r.IsComplete && !r.IsHistoricalImport)
                ? _archiveRecords.Where(r => r.IsComplete && !r.IsHistoricalImport).ToList()
                : _archiveRecords;
            cohorts = ComparisonReport.BuildReasoningScalingCohorts(allComplete);
        }

        _isInitializing = true;
        try
        {
            var prevCohort = (ReasoningCohortComboBox.SelectedItem as ComboOption<ReasoningScalingCohort?>)?.Value?.CohortKey;
            var cohortOptions = cohorts
                .Select(c => new ComboOption<ReasoningScalingCohort?>(c, $"{c.DisplayName} ({c.Points.Count} Stufen · ★ {c.SweetSpotLevel})"))
                .ToList();

            ReasoningCohortComboBox.ItemsSource = cohortOptions;
            if (cohortOptions.Count > 0)
            {
                var matchIdx = cohortOptions.FindIndex(o => string.Equals(o.Value?.CohortKey, prevCohort, StringComparison.OrdinalIgnoreCase));
                ReasoningCohortComboBox.SelectedIndex = matchIdx >= 0 ? matchIdx : 0;
            }
            else
            {
                ReasoningCohortComboBox.SelectedIndex = -1;
            }
        }
        finally
        {
            _isInitializing = false;
        }

        RenderSelectedReasoningCohort();

        if (candidateRecords.Count > 0)
        {
            var rep = candidateRecords.OrderByDescending(r => r.IsComplete).ThenByDescending(r => r.CompletedAt).First();
            UpdateSubBreakdowns(rep);
        }
    }

    private void ReasoningCohortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            RenderSelectedReasoningCohort();
        }
    }

    private void ShowPillarLinesCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (ReasoningVectorChart is not null)
        {
            ReasoningVectorChart.ShowPillarLines = ShowPillarLinesCheckBox.IsChecked == true;
        }
    }

    private void RenderSelectedReasoningCohort()
    {
        var cohort = GetSelectedComboValue<ReasoningScalingCohort?>(ReasoningCohortComboBox, null);
        ReasoningVectorChart.SetCohort(cohort);

        _reasoningEffRows.Clear();
        if (cohort is null)
        {
            return;
        }

        foreach (var pt in cohort.Points)
        {
            _reasoningEffRows.Add(ReasoningEfficiencyRow.FromPoint(pt, cohort.BaselineLevel));
        }
    }

    // ==================== TAB 3: PAIRED COMPARISON ====================

    private void RefreshPairSelectors()
    {
        var inv = CultureInfo.InvariantCulture;
        var choices = _archiveRecords
            .OrderByDescending(r => r.CompletedAt)
            .Select(r => new ArchivedRunChoice(
                r.RecordId,
                $"{r.ModelFamily} ({r.Quant}) · [{r.EffectiveReasoningLevel}] · {r.KvCacheKey} · {RuntimeKeys.DisplayBackend(r.Backend)} · {(r.CompositeHarmonicBps / 100.0).ToString("0.0", inv)}% · {r.CompletedAt.LocalDateTime:MM-dd HH:mm}",
                $"{r.ModelFamily} ({r.Quant}) [{r.EffectiveReasoningLevel}, {r.KvCacheKey}]",
                r,
                _inMemoryRunsByRecordId.GetValueOrDefault(r.RecordId)))
            .ToList();

        _isInitializing = true;
        try
        {
            var prevA = (PairAComboBox.SelectedItem as ArchivedRunChoice)?.RecordId;
            var prevB = (PairBComboBox.SelectedItem as ArchivedRunChoice)?.RecordId;

            PairAComboBox.ItemsSource = choices;
            PairBComboBox.ItemsSource = choices;

            if (choices.Count > 0)
            {
                var idxA = !string.IsNullOrWhiteSpace(prevA) ? choices.FindIndex(c => c.RecordId == prevA) : -1;
                PairAComboBox.SelectedIndex = idxA >= 0 ? idxA : 0;

                var idxB = !string.IsNullOrWhiteSpace(prevB) ? choices.FindIndex(c => c.RecordId == prevB) : -1;
                PairBComboBox.SelectedIndex = idxB >= 0 ? idxB : (choices.Count > 1 ? 1 : 0);
            }
            else
            {
                PairAComboBox.SelectedIndex = -1;
                PairBComboBox.SelectedIndex = -1;
            }
        }
        finally
        {
            _isInitializing = false;
        }

        UpdatePairComparison();
    }

    private void PairComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            UpdatePairComparison();
        }
    }

    private void SwapPairButton_Click(object sender, RoutedEventArgs e)
    {
        if (PairAComboBox.Items.Count < 2)
        {
            return;
        }

        var idxA = PairAComboBox.SelectedIndex;
        var idxB = PairBComboBox.SelectedIndex;
        _isInitializing = true;
        PairAComboBox.SelectedIndex = idxB;
        PairBComboBox.SelectedIndex = idxA;
        _isInitializing = false;
        UpdatePairComparison();
    }

    private void SameModelReasoningPairButton_Click(object sender, RoutedEventArgs e)
    {
        var cohorts = ComparisonReport.BuildReasoningScalingCohorts(_archiveRecords);
        if (cohorts.Count == 0)
        {
            MessageBox.Show(this, "Keine Multi-Reasoning-Kohorte (>= 2 Reasoning-Stufen für dasselbe Modell + Backend + KV) im Archiv gefunden.", "Keine Kohorte", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var currentA = PairAComboBox.SelectedItem as ArchivedRunChoice;
        var cohort = currentA is not null
            ? cohorts.FirstOrDefault(c => string.Equals(c.ModelGroupKey, currentA.Record.ModelGroupKey, StringComparison.OrdinalIgnoreCase)) ?? cohorts[0]
            : cohorts[0];

        var targetLevel = !string.Equals(cohort.SweetSpotLevel, cohort.BaselineLevel, StringComparison.OrdinalIgnoreCase)
            ? cohort.SweetSpotLevel
            : (!string.Equals(cohort.PeakScoreLevel, cohort.BaselineLevel, StringComparison.OrdinalIgnoreCase)
                ? cohort.PeakScoreLevel
                : cohort.Points.Last().ReasoningLevel);

        var pointA = cohort.Points.FirstOrDefault(p => string.Equals(p.ReasoningLevel, targetLevel, StringComparison.OrdinalIgnoreCase)) ?? cohort.Points.Last();
        var pointB = cohort.Points.FirstOrDefault(p => string.Equals(p.ReasoningLevel, cohort.BaselineLevel, StringComparison.OrdinalIgnoreCase)) ?? cohort.Points.First();

        if (PairAComboBox.ItemsSource is List<ArchivedRunChoice> choices)
        {
            var idxA = choices.FindIndex(c => string.Equals(c.RecordId, pointA.RepresentativeRecordId, StringComparison.OrdinalIgnoreCase));
            var idxB = choices.FindIndex(c => string.Equals(c.RecordId, pointB.RepresentativeRecordId, StringComparison.OrdinalIgnoreCase));
            if (idxA >= 0 && idxB >= 0)
            {
                _isInitializing = true;
                PairAComboBox.SelectedIndex = idxA;
                PairBComboBox.SelectedIndex = idxB;
                _isInitializing = false;
                UpdatePairComparison();
            }
        }
    }

    private void UpdatePairComparison()
    {
        _pairPillarRows.Clear();
        _pairItemDiffRows.Clear();

        if (PairAComboBox.SelectedItem is not ArchivedRunChoice choiceA
            || PairBComboBox.SelectedItem is not ArchivedRunChoice choiceB)
        {
            PairVerdictTextBlock.Text = "Mindestens zwei Läufe im Archiv wählen, um den Lean-4-exakten Paarvergleich anzuzeigen.";
            PairSharedItemsPill.Text = "Shared: —";
            PairSkippedItemsPill.Text = "Ctx-Skip exkl.: —";
            PairBootstrapPill.Text = "Bootstrap 95% CI: —";
            PairSignPPill.Text = "Sign p: —";
            PairCliffsPill.Text = "Cliff's δ: —";
            PairWinsPill.Text = "A / Tie / B: —";
            PairThinkDeltaPill.Text = "Think-Tok Δ: —";
            return;
        }

        var result = ComparisonReport.ComputePairedComparison(choiceA.Record, choiceB.Record, choiceA.PairLabel, choiceB.PairLabel);
        var inv = CultureInfo.InvariantCulture;

        PairVerdictTextBlock.Text = result.StatisticalVerdict;
        PairSharedItemsPill.Text = $"Shared: {result.SharedExecutedItems}";
        PairSkippedItemsPill.Text = $"Ctx-Skip exkl.: {result.ExcludedContextSkippedItems}";
        PairBootstrapPill.Text = $"Bootstrap 95% CI: [{(result.Bootstrap95LowerBps / 100.0).ToString("0.00", inv)}, {(result.Bootstrap95UpperBps / 100.0).ToString("0.00", inv)}] pp";
        PairSignPPill.Text = $"Sign p: {(result.ExactSignPValueBps / 10_000.0).ToString("0.0000", inv)}";
        PairCliffsPill.Text = $"Cliff's δ: {(result.CliffsDeltaBps / 10_000.0).ToString("+0.000;-0.000;0.000", inv)} [{result.CliffsMagnitude}]";
        PairWinsPill.Text = $"A / Tie / B: {result.WinsA} / {result.Ties} / {result.WinsB}";
        PairThinkDeltaPill.Text = $"Think-Tok Δ: {result.MeanThinkingTokensDiff.ToString("+0;-0;0", inv)} ({result.MeanThinkingTokensA} vs {result.MeanThinkingTokensB})";

        foreach (var pc in result.PillarComparisons)
        {
            _pairPillarRows.Add(PillarPairRow.FromEntry(pc));
        }

        foreach (var itemDiff in result.ItemDiffs)
        {
            _pairItemDiffRows.Add(PairedItemDiffRow.FromItem(itemDiff));
        }
    }

    // ==================== TAB 4: ARCHIV & HTML-DASHBOARD ====================

    private void ArchiveFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            RefreshLeaderboard();
        }
    }

    private void ArchiveSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            RefreshLeaderboard();
        }
    }

    private void RefreshLeaderboard()
    {
        var groupBy = GetSelectedComboValue(ArchiveGroupByComboBox, ComparisonGroupBy.Auto);
        var scope = GetSelectedComboValue(ArchiveScopeComboBox, ComparisonScope.CompleteRuns);
        var agg = GetSelectedComboValue(ArchiveAggComboBox, ComparisonAggregateMode.Mean);
        var reasonFilter = GetSelectedComboValue(ArchiveReasonComboBox, "all");
        var search = ArchiveSearchTextBox.Text.Trim();

        IEnumerable<ArchivedRunRecord> filtered = _archiveRecords;
        if (!string.Equals(reasonFilter, "all", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(r => string.Equals(
                ReasoningLevel.Normalize(r.EffectiveReasoningLevel),
                reasonFilter,
                StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            filtered = filtered.Where(r =>
                r.ModelId.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.ModelFamily.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.Quant.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.Backend.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.KvCacheKey.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.EffectiveReasoningLevel.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var entries = ComparisonReport.BuildLeaderboard(filtered.ToList(), groupBy, scope, agg);
        _leaderboardRows.Clear();
        foreach (var entry in entries)
        {
            _leaderboardRows.Add(LeaderboardRow.FromEntry(entry));
        }
    }

    private async void ReloadArchiveButton_Click(object sender, RoutedEventArgs e)
    {
        await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false);
        RunStatusTextBlock.Text = $"Archiv neu geladen ({_archiveRecords.Count} Läufe).";
    }

    private async void LoadSelectedRunButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadSelectedLeaderboardRunAsync();
    }

    private async void ArchiveLeaderboardDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        await LoadSelectedLeaderboardRunAsync();
    }

    private async Task LoadSelectedLeaderboardRunAsync()
    {
        if (ArchiveLeaderboardDataGrid.SelectedItem is not LeaderboardRow row)
        {
            MessageBox.Show(this, "Bitte zuerst einen Eintrag in der Rangliste auswählen.", "Kein Lauf ausgewählt", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var rec = row.Entry.RepresentativeRecord;
        await DisplayArchivedRunInOverviewAsync(rec);

        if (RawRunComboBox.ItemsSource is List<ArchivedRunChoice> choices)
        {
            var idx = choices.FindIndex(c => string.Equals(c.RecordId, rec.RecordId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                RawRunComboBox.SelectedIndex = idx;
            }
        }

        MainTabControl.SelectedIndex = 0;
        RunStatusTextBlock.Text = $"Archiv-Lauf geladen: {rec.ModelFamily} ({rec.Quant}) [{rec.EffectiveReasoningLevel}]";
    }

    private void OpenHtmlDashboardButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var groupBy = GetSelectedComboValue(ArchiveGroupByComboBox, ComparisonGroupBy.Auto);
            var (htmlPath, _) = ComparisonHtmlWriter.WriteReports(_archiveRecords, _paths.ArchiveRoot, groupBy);
            Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true });
            RunStatusTextBlock.Text = $"HTML-Dashboard geöffnet: {htmlPath}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"HTML-Dashboard konnte nicht geöffnet werden:\n\n{ex.Message}", "Report-Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CopyOpenCsvButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var groupBy = GetSelectedComboValue(ArchiveGroupByComboBox, ComparisonGroupBy.Auto);
            var (_, csvPath) = ComparisonHtmlWriter.WriteReports(_archiveRecords, _paths.ArchiveRoot, groupBy);
            try
            {
                Clipboard.SetText(csvPath);
            }
            catch
            {
                // Clipboard can occasionally fail if locked by another process.
            }

            Process.Start(new ProcessStartInfo(csvPath) { UseShellExecute = true });
            RunStatusTextBlock.Text = $"CSV-Pfad kopiert & geöffnet: {csvPath}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"CSV-Export fehlgeschlagen:\n\n{ex.Message}", "CSV-Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenArchiveFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_paths.ArchiveRoot);
            Process.Start(new ProcessStartInfo(_paths.ArchiveRoot) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Archiv-Ordner konnte nicht geöffnet werden:\n\n{ex.Message}", "Ordner-Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ==================== TAB 5: KAMPAGNE (AUTOTUNER) ====================

    private string _autoTunerPrefilledUrl = string.Empty;
    private bool _autoTunerUrlEdited;
    private bool _updatingAutoTunerUrl;

    private void AutoDiscoverButton_Click(object sender, RoutedEventArgs e)
    {
        var manualToken = string.IsNullOrWhiteSpace(AutoTunerTokenTextBox.Text) ? null : AutoTunerTokenTextBox.Text.Trim();
        var conn = AutoTunerDiscovery.Discover(manualUrl: null, manualToken: manualToken);
        if (conn is null)
        {
            AutoTunerStatusPillText.Text = "Auto-Discover: Kein Sidecar / Env gefunden";
            return;
        }

        _updatingAutoTunerUrl = true;
        AutoTunerUrlTextBox.Text = conn.BaseUrl;
        _autoTunerPrefilledUrl = conn.BaseUrl;
        _autoTunerUrlEdited = false;
        _updatingAutoTunerUrl = false;
        if (!string.IsNullOrWhiteSpace(conn.Token))
        {
            AutoTunerTokenTextBox.Text = conn.Token;
        }

        AutoTunerStatusPillText.Text = $"Entdeckt ({conn.Source}): {conn.BaseUrl}";
        SaveSettingsSafe();
    }

    private async void ConnectAutoTunerButton_Click(object sender, RoutedEventArgs e)
    {
        var enteredUrl = string.IsNullOrWhiteSpace(AutoTunerUrlTextBox.Text) ? null : AutoTunerUrlTextBox.Text.Trim();
        var manualToken = string.IsNullOrWhiteSpace(AutoTunerTokenTextBox.Text) ? null : AutoTunerTokenTextBox.Text.Trim();
        var discovered = AutoTunerDiscovery.Discover();
        var manualUrl = !_autoTunerUrlEdited && discovered is not null && manualToken is null
            ? null
            : (enteredUrl is not null && discovered is not null
               && string.Equals(AutoTunerDiscovery.NormalizeBaseUrl(enteredUrl), discovered.BaseUrl, StringComparison.OrdinalIgnoreCase)
               && manualToken is null
                ? null
                : enteredUrl);

        var conn = AutoTunerDiscovery.Discover(manualUrl, manualToken)
            ?? new AutoTunerConnection
            {
                BaseUrl = AutoTunerDiscovery.NormalizeBaseUrl(enteredUrl ?? "http://127.0.0.1:1233"),
                Token = manualToken ?? string.Empty,
                Source = "manual"
            };

        ConnectAutoTunerButton.IsEnabled = false;
        AutoTunerStatusPillText.Text = $"Verbinde mit {conn.BaseUrl}...";

        try
        {
            var (health, models, runtimes, status) = await Task.Run(async () =>
            {
                using var client = new AutoTunerClient(conn);
                var h = await client.GetHealthAsync(_shutdownCts.Token).ConfigureAwait(false);
                var m = await client.GetModelsAsync(_shutdownCts.Token).ConfigureAwait(false);
                var r = await client.GetRuntimesAsync(_shutdownCts.Token).ConfigureAwait(false);
                var s = await client.GetStatusAsync(_shutdownCts.Token).ConfigureAwait(false);
                return (h, m, r, s);
            }, _shutdownCts.Token);

            _campaignModels.Clear();
            foreach (var m in models)
            {
                var isActive = string.Equals(m.Id, status.ActiveModel, StringComparison.OrdinalIgnoreCase);
                _campaignModels.Add(new SelectableModelItem { Model = m, IsChecked = m.Runnable && isActive });
            }

            if (_campaignModels.All(x => !x.IsChecked) && _campaignModels.FirstOrDefault(x => x.Runnable) is { } firstRunnable)
            {
                firstRunnable.IsChecked = true;
            }

            _campaignRuntimes.Clear();
            foreach (var r in runtimes)
            {
                _campaignRuntimes.Add(new SelectableRuntimeItem { Runtime = r, IsChecked = r.Available && r.IsDefault });
            }

            var memText = status.Memory?.FormatSummary();
            var statusParts = new List<string>
            {
                $"AutoTuner {health.Version}",
                $"{status.Status}{(status.IsManualServer ? " [manuell]" : string.Empty)}{(string.IsNullOrWhiteSpace(status.ActiveModel) ? "" : $" ({status.ActiveModel})")}",
                $"{models.Count} Modelle · {runtimes.Count} Runtimes"
            };
            if (!string.IsNullOrWhiteSpace(memText))
            {
                statusParts.Add(memText);
            }

            AutoTunerStatusPillText.Text = string.Join(" · ", statusParts);
            _updatingAutoTunerUrl = true;
            AutoTunerUrlTextBox.Text = conn.BaseUrl;
            _autoTunerPrefilledUrl = conn.BaseUrl;
            _autoTunerUrlEdited = false;
            _updatingAutoTunerUrl = false;
            SaveSettingsSafe();
        }
        catch (Exception ex)
        {
            AutoTunerStatusPillText.Text = $"Verbindung fehlgeschlagen: {ex.Message}";
            MessageBox.Show(this, $"AutoTuner-Verbindung fehlgeschlagen:\n\n{ex.Message}", "AutoTuner Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            ConnectAutoTunerButton.IsEnabled = true;
        }
    }

    private void SelectAllModels_Click(object sender, RoutedEventArgs e)
    {
        foreach (var m in _campaignModels.Where(x => x.Runnable)) m.IsChecked = true;
    }

    private void SelectNoModels_Click(object sender, RoutedEventArgs e)
    {
        foreach (var m in _campaignModels) m.IsChecked = false;
    }

    private void SelectAllRuntimes_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _campaignRuntimes.Where(x => x.Available)) r.IsChecked = true;
    }

    private void SelectNoRuntimes_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _campaignRuntimes) r.IsChecked = false;
    }

    private void StopCampaignAfterRunButton_Click(object sender, RoutedEventArgs e)
    {
        _stopAfterCurrentRun = true;
        StopCampaignAfterRunButton.IsEnabled = false;
        CampaignProgressSummaryText.Text = "Stoppt nach dem aktuell laufenden Kampagnen-Eintrag...";
    }

    private void AbortCampaignButton_Click(object sender, RoutedEventArgs e)
    {
        _manualAbortCts?.Cancel();
        AbortCampaignButton.IsEnabled = false;
        CampaignProgressSummaryText.Text = "Kampagnen-Abbruch angefordert...";
    }

    private async void StartCampaignButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            return;
        }

        var selectedModels = _campaignModels.Where(m => m.IsChecked).Select(m => m.Id).ToList();
        if (selectedModels.Count == 0)
        {
            MessageBox.Show(this, "Bitte zuerst AutoTuner verbinden und mindestens ein Modell markieren.", "Keine Modelle ausgewählt", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryBuildBenchmarkOptions(requireModel: false, out var baseOptions, out var optError) || baseOptions is null)
        {
            MessageBox.Show(this, optError ?? "Ungültige Optionen.", "Optionen prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        if (!int.TryParse(CampRepeatsTextBox.Text.Trim(), NumberStyles.Integer, inv, out var campRepeats) || campRepeats < 1)
        {
            MessageBox.Show(this, "Wiederholungen muss >= 1 sein.", "Ungültige Wiederholungen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        int? campBudget = null;
        var rawBudget = CampReasoningBudgetTextBox.Text.Trim();
        if (!string.IsNullOrEmpty(rawBudget))
        {
            if (!int.TryParse(rawBudget, NumberStyles.Integer, inv, out var parsedBudget) || parsedBudget < 0)
            {
                MessageBox.Show(this, "Reasoning-Budget muss >= 0 oder leer sein.", "Ungültiges Budget", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            campBudget = parsedBudget;
        }

        var selectedRuntimes = _campaignRuntimes.Where(r => r.IsChecked).Select(r => r.Id).ToList();
        var kvModes = CollectCheckedCampaignKvModes();
        var reasonLevels = CollectCheckedCampaignReasoningLevels();
        var ctxCap = GetSelectedComboValue<int?>(CampContextCapComboBox, null);

        var plan = new CampaignPlan
        {
            AutoTunerUrl = string.IsNullOrWhiteSpace(AutoTunerUrlTextBox.Text) ? null : AutoTunerUrlTextBox.Text.Trim(),
            AutoTunerToken = string.IsNullOrWhiteSpace(AutoTunerTokenTextBox.Text) ? null : AutoTunerTokenTextBox.Text.Trim(),
            SelectedModelIds = selectedModels,
            SelectedRuntimeIds = selectedRuntimes,
            KvSweepModes = kvModes,
            ReasoningSweepLevels = reasonLevels,
            ReasoningBudgetTokens = campBudget ?? baseOptions.ReasoningBudgetTokens,
            MaxContextCapTokens = ctxCap,
            BaseOptions = baseOptions,
            Repeats = campRepeats,
            ForceRestartOnSwitch = CampForceRestartCheck.IsChecked == true,
            ResetModelSettingsAfterSweep = CampResetSettingsCheck.IsChecked == true,
            StopServerWhenDone = CampStopWhenDoneCheck.IsChecked == true
        };

        SaveSettingsSafe();
        SetRunningState(isRunning: true, isCampaign: true);
        _stopAfterCurrentRun = false;
        _manualAbortCts?.Dispose();
        _manualAbortCts = new CancellationTokenSource();

        _campaignMatrixRows.Clear();
        _campaignRowsByIndex.Clear();
        _liveTaskRows.Clear();
        _liveCompletedItems.Clear();
        _consoleBuilder.Clear();
        _consoleInThinkingBlock = false;
        LiveStreamConsoleTextBox.Clear();
        _streamFlushTimer.Start();

        var streamProgress = new QueuedProgress<ChatStreamDelta>(_streamQueue);
        var currentActiveReasoning = "default";

        try
        {
            var result = await Task.Run(async () =>
            {
                void OnItemUpdated(CampaignMatrixItem item)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (item.Status == CampaignItemStatus.Running)
                        {
                            currentActiveReasoning = item.ReasoningLevel;
                            _liveTaskRows.Clear();
                            _liveCompletedItems.Clear();
                            _activeRunCompletedCount = 0;
                            _activeRunExpectedTotalItems = EstimateExpectedTaskCount(baseOptions);
                            ActiveRunContextLabel.Text = $"Kampagne #{item.Index}/{item.TotalCount}: {item.ModelId} · kv={item.KvMode} · [{item.ReasoningLevel}]";
                        }

                        if (_campaignRowsByIndex.TryGetValue(item.Index, out var row))
                        {
                            row.UpdateFrom(item);
                        }
                        else
                        {
                            var newRow = CampaignMatrixRow.FromItem(item);
                            _campaignRowsByIndex[item.Index] = newRow;
                            _campaignMatrixRows.Add(newRow);
                        }

                        var doneCount = _campaignMatrixRows.Count(r => r.Status is CampaignItemStatus.Completed or CampaignItemStatus.Failed or CampaignItemStatus.Skipped);
                        CampaignProgressSummaryText.Text = $"{doneCount} / {item.TotalCount} abgeschlossen";
                        RunProgressBar.Value = item.TotalCount > 0 ? (doneCount * 100.0 / item.TotalCount) : 0;
                    });
                }

                void OnProgress(string msg)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        RunStatusTextBlock.Text = msg;
                        AppendConsoleLine($"[KAMPAGNE] {msg}");
                    });
                }

                void OnItemCompleted(PillarItemResult item)
                {
                    Dispatcher.BeginInvoke(() => HandleLiveItemCompleted(item, currentActiveReasoning));
                }

                return await CampaignRunner.RunAsync(
                    plan,
                    OnItemUpdated,
                    () => _stopAfterCurrentRun,
                    OnProgress,
                    streamProgress,
                    OnItemCompleted,
                    _shutdownCts.Token,
                    _manualAbortCts.Token).ConfigureAwait(false);
            }, _shutdownCts.Token);

            FlushStreamQueue();

            foreach (var r in result.CompletedRuns)
            {
                _inMemoryRunsByRecordId[r.RecordId] = r;
            }

            var latest = result.CompletedRuns.LastOrDefault();
            if (latest is not null)
            {
                DisplayFullRunInOverview(latest, isArchivePreview: false);
            }

            var completedOk = result.Items.Count(i => i.Status == CampaignItemStatus.Completed);
            CampaignProgressSummaryText.Text = $"Fertig: {completedOk}/{result.Items.Count} erfolgreich";
            RunProgressBar.Value = 100;
            RunStatusTextBlock.Text = $"Kampagne beendet ({completedOk}/{result.Items.Count} Läufe erfolgreich).";

            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false, selectRecordId: latest?.RecordId);
        }
        catch (OperationCanceledException)
        {
            CampaignProgressSummaryText.Text = "Kampagne abgebrochen.";
            RunStatusTextBlock.Text = "Kampagne abgebrochen.";
        }
        catch (Exception ex)
        {
            FlushStreamQueue();
            CampaignProgressSummaryText.Text = $"Fehler: {ex.Message}";
            RunStatusTextBlock.Text = $"Kampagnen-Fehler: {ex.Message}";
            MessageBox.Show(this, $"Kampagne fehlgeschlagen:\n\n{ex.Message}", "Kampagnen-Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _streamFlushTimer.Stop();
            FlushStreamQueue();
            SetRunningState(isRunning: false, isCampaign: true);
        }
    }

    // ==================== TAB 6: RAW OUTPUTS & VERIFIKATION ====================

    private void RefreshRawRunSelector(string? selectRecordId = null)
    {
        var choices = _archiveRecords
            .OrderByDescending(r => r.CompletedAt)
            .Select(r => new ArchivedRunChoice(
                r.RecordId,
                $"{r.ModelId} · [{r.EffectiveReasoningLevel}] · {r.KvCacheKey} · {r.StartedAt.LocalDateTime:yyyy-MM-dd HH:mm}",
                $"{r.ModelFamily} ({r.Quant}) [{r.EffectiveReasoningLevel}]",
                r,
                _inMemoryRunsByRecordId.GetValueOrDefault(r.RecordId)))
            .ToList();

        _isInitializing = true;
        try
        {
            var prev = selectRecordId ?? (RawRunComboBox.SelectedItem as ArchivedRunChoice)?.RecordId;
            RawRunComboBox.ItemsSource = choices;
            if (choices.Count > 0)
            {
                var idx = !string.IsNullOrWhiteSpace(prev) ? choices.FindIndex(c => string.Equals(c.RecordId, prev, StringComparison.OrdinalIgnoreCase)) : -1;
                RawRunComboBox.SelectedIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                RawRunComboBox.SelectedIndex = -1;
            }
        }
        finally
        {
            _isInitializing = false;
        }

        _ = RefreshRawItemsForSelectedRunAsync();
    }

    private async void RawRunComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            await RefreshRawItemsForSelectedRunAsync();
        }
    }

    private async void RawStatusFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            await RefreshRawItemsForSelectedRunAsync();
        }
    }

    private void RawItemComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            DisplaySelectedRawItem();
        }
    }

    private async Task RefreshRawItemsForSelectedRunAsync(string? preferPillarId = null, string? preferItemId = null)
    {
        if (RawRunComboBox.SelectedItem is not ArchivedRunChoice choice)
        {
            RawItemComboBox.ItemsSource = Array.Empty<RawItemChoice>();
            ClearRawItemDisplay();
            return;
        }

        var fullRun = choice.InMemoryRun ?? await ResolveFullRunAsync(choice.Record);
        var filter = GetSelectedComboValue(RawStatusFilterComboBox, "all");

        bool MatchesFilter(string status, bool skipped) => filter switch
        {
            "passed" => string.Equals(status, "Passed", StringComparison.OrdinalIgnoreCase),
            "failed" => !skipped && !string.Equals(status, "Passed", StringComparison.OrdinalIgnoreCase),
            "skipped" => skipped || status.StartsWith("Skipped", StringComparison.OrdinalIgnoreCase),
            _ => true
        };

        var items = new List<RawItemChoice>();
        if (fullRun is not null)
        {
            foreach (var it in fullRun.AllItemsSorted)
            {
                if (!MatchesFilter(it.Status, it.SkippedDueToContextLimit)) continue;
                var label = $"{it.ItemId} [{it.PillarId} · {(it.SkippedDueToContextLimit ? "—" : LiveTaskRow.FormatPct(it.ScoreBps))} · {it.Status}]";
                items.Add(new RawItemChoice(it.ItemId, it.PillarId, it.Status, it.ScoreBps, label, it, null, fullRun.EffectiveReasoningLevel));
            }
        }
        else
        {
            foreach (var it in choice.Record.Items)
            {
                if (!MatchesFilter(it.Status, it.SkippedDueToContextLimit)) continue;
                var label = $"{it.ItemId} [{it.PillarId} · {(it.SkippedDueToContextLimit ? "—" : LiveTaskRow.FormatPct(it.ScoreBps))} · {it.Status}]";
                items.Add(new RawItemChoice(it.ItemId, it.PillarId, it.Status, it.ScoreBps, label, null, it, choice.Record.EffectiveReasoningLevel));
            }
        }

        _isInitializing = true;
        try
        {
            var prevItem = preferItemId ?? (RawItemComboBox.SelectedItem as RawItemChoice)?.ItemId;
            RawItemComboBox.ItemsSource = items;
            if (items.Count > 0)
            {
                var idx = !string.IsNullOrWhiteSpace(prevItem)
                    ? items.FindIndex(x => string.Equals(x.ItemId, prevItem, StringComparison.OrdinalIgnoreCase)
                                           && (string.IsNullOrWhiteSpace(preferPillarId) || string.Equals(x.PillarId, preferPillarId, StringComparison.OrdinalIgnoreCase)))
                    : -1;
                RawItemComboBox.SelectedIndex = idx >= 0 ? idx : 0;
            }
            else
            {
                RawItemComboBox.SelectedIndex = -1;
            }
        }
        finally
        {
            _isInitializing = false;
        }

        DisplaySelectedRawItem();
    }

    private void SelectRawItemByIds(string pillarId, string itemId)
    {
        if (RawItemComboBox.ItemsSource is List<RawItemChoice> list)
        {
            var idx = list.FindIndex(x =>
                string.Equals(x.PillarId, pillarId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.ItemId, itemId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                RawItemComboBox.SelectedIndex = idx;
                return;
            }
        }

        _ = RefreshRawItemsForSelectedRunAsync(pillarId, itemId);
    }

    private void DisplaySelectedRawItem()
    {
        if (RawItemComboBox.SelectedItem is not RawItemChoice item)
        {
            ClearRawItemDisplay();
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        if (item.FullItem is { } fi)
        {
            var totalGenTok = fi.EstimatedThinkingTokens + fi.EstimatedAnswerTokens;
            var thinkShare = totalGenTok > 0 ? FixedPointStats.RoundDivToEven(10_000L * fi.EstimatedThinkingTokens, totalGenTok) : 0L;

            RawMetricScoreText.Text = $"Score: {(fi.SkippedDueToContextLimit ? "—" : LiveTaskRow.FormatPct(fi.ScoreBps))}";
            RawMetricStatusText.Text = $"Status: {fi.Status}";
            RawMetricReasoningText.Text = $"Reasoning: {item.EffectiveReasoningLevel}";
            RawMetricThinkText.Text = $"Thinking-Tok: {fi.EstimatedThinkingTokens.ToString("N0", inv)} ({(thinkShare / 100.0).ToString("0.0", inv)}%)";
            RawMetricAnswerText.Text = $"Answer-Tok: {fi.EstimatedAnswerTokens.ToString("N0", inv)}";
            RawMetricPromptText.Text = $"Prompt-Tok: {(fi.PromptTokens?.ToString("N0", inv) ?? "—")}";
            RawMetricDurationText.Text = $"Dauer: {LiveTaskRow.FormatDuration(fi.DurationMs)}";
            RawMetricSpeedText.Text = $"Gen tok/s: {(fi.GenTokPerSec is > 0 ? fi.GenTokPerSec.Value.ToString("0.0", inv) : "—")}";
            RawMetricFlagsText.Text = $"Loop/Trunc: {(fi.ThinkingLoopDetected ? "Ja" : "Nein")} / {(fi.TruncatedInThinking ? "Ja" : "Nein")}";

            RawPromptTextBox.Text = string.IsNullOrEmpty(fi.RawPrompt) ? "(Kein Prompt gespeichert)" : fi.RawPrompt;
            RawThinkingTextBox.Text = string.IsNullOrEmpty(fi.RawThinking) ? "(Kein Reasoning / <think>-Block erzeugt)" : fi.RawThinking;
            RawAssistantTextBox.Text = string.IsNullOrEmpty(fi.RawAssistantOutput) ? "(Kein Assistant-Output)" : fi.RawAssistantOutput;
            RawVerificationTextBox.Text = string.IsNullOrEmpty(fi.VerificationLog) ? "(Kein Verifikations-Log)" : fi.VerificationLog;
        }
        else if (item.ArchivedItem is { } ai)
        {
            var totalGenTok = ai.EstimatedThinkingTokens + ai.EstimatedAnswerTokens;
            var thinkShare = totalGenTok > 0 ? FixedPointStats.RoundDivToEven(10_000L * ai.EstimatedThinkingTokens, totalGenTok) : 0L;

            RawMetricScoreText.Text = $"Score: {(ai.SkippedDueToContextLimit ? "—" : LiveTaskRow.FormatPct(ai.ScoreBps))}";
            RawMetricStatusText.Text = $"Status: {ai.Status}";
            RawMetricReasoningText.Text = $"Reasoning: {item.EffectiveReasoningLevel}";
            RawMetricThinkText.Text = $"Thinking-Tok: {ai.EstimatedThinkingTokens.ToString("N0", inv)} ({(thinkShare / 100.0).ToString("0.0", inv)}%)";
            RawMetricAnswerText.Text = $"Answer-Tok: {ai.EstimatedAnswerTokens.ToString("N0", inv)}";
            RawMetricPromptText.Text = $"Prompt-Tok: {(ai.PromptTokens?.ToString("N0", inv) ?? "—")}";
            RawMetricDurationText.Text = $"Dauer: {LiveTaskRow.FormatDuration(ai.DurationMs)}";
            RawMetricSpeedText.Text = $"Gen tok/s: {(ai.GenTokPerSec is > 0 ? ai.GenTokPerSec.Value.ToString("0.0", inv) : "—")}";
            RawMetricFlagsText.Text = $"Loop/Trunc: {(ai.ThinkingLoopDetected ? "Ja" : "Nein")} / {(ai.TruncatedInThinking ? "Ja" : "Nein")}";

            var runDirNote = (RawRunComboBox.SelectedItem as ArchivedRunChoice)?.Record.RunDirectory;
            var infoSuffix = string.IsNullOrWhiteSpace(runDirNote)
                ? "Hinweis: Vollständige Raw-Texte liegen nur in run_result.json eines lokalen Laufs vor."
                : $"Hinweis: run_result.json wurde unter '{runDirNote}' nicht gefunden; zeige archivierte Zusammenfassung.";

            RawPromptTextBox.Text = $"[Archiv-Eintrag] {ai.ItemId} ({ai.PillarId} · {ai.Category} · {ai.Tier})\n{infoSuffix}";
            RawThinkingTextBox.Text = $"Thinking-Chars: {ai.ThinkingChars.ToString("N0", inv)} · Geschätzte Thinking-Tokens: {ai.EstimatedThinkingTokens.ToString("N0", inv)}\n{infoSuffix}";
            RawAssistantTextBox.Text = $"Geschätzte Answer-Tokens: {ai.EstimatedAnswerTokens.ToString("N0", inv)}\n{infoSuffix}";
            RawVerificationTextBox.Text = string.Join("\n",
                $"Item: {ai.ItemId} · Säule: {ai.PillarId} · Kategorie: {ai.Category} · Stufe: {ai.Tier}",
                $"Status: {ai.Status} · Passed: {ai.Passed} · Score: {LiveTaskRow.FormatPct(ai.ScoreBps)}",
                $"Kontext-Skip: {ai.SkippedDueToContextLimit} · Loop: {ai.ThinkingLoopDetected} · Truncated in Thinking: {ai.TruncatedInThinking}",
                infoSuffix);
        }
    }

    private void ClearRawItemDisplay()
    {
        RawMetricScoreText.Text = "Score: —";
        RawMetricStatusText.Text = "Status: —";
        RawMetricReasoningText.Text = "Reasoning: —";
        RawMetricThinkText.Text = "Thinking-Tok: —";
        RawMetricAnswerText.Text = "Answer-Tok: —";
        RawMetricPromptText.Text = "Prompt-Tok: —";
        RawMetricDurationText.Text = "Dauer: —";
        RawMetricSpeedText.Text = "Gen tok/s: —";
        RawMetricFlagsText.Text = "Loop/Trunc: —";

        RawPromptTextBox.Clear();
        RawThinkingTextBox.Clear();
        RawAssistantTextBox.Clear();
        RawVerificationTextBox.Clear();
    }

    private async Task<BenchmarkRunResult?> ResolveFullRunAsync(ArchivedRunRecord rec)
    {
        if (_inMemoryRunsByRecordId.TryGetValue(rec.RecordId, out var mem))
        {
            return mem;
        }

        if (_loadedDiskRunsByRecordId.TryGetValue(rec.RecordId, out var cached))
        {
            return cached;
        }

        if (string.IsNullOrWhiteSpace(rec.RunDirectory))
        {
            return null;
        }

        var jsonPath = Path.Combine(rec.RunDirectory, "run_result.json");
        if (!File.Exists(jsonPath))
        {
            return null;
        }

        try
        {
            var loaded = await Task.Run(() =>
            {
                var json = File.ReadAllText(jsonPath, Encoding.UTF8);
                return JsonSerializer.Deserialize<BenchmarkRunResult>(json, RunResultJsonOptions);
            }, _shutdownCts.Token).ConfigureAwait(true);

            if (loaded is not null)
            {
                _loadedDiskRunsByRecordId[rec.RecordId] = loaded;
            }

            return loaded;
        }
        catch
        {
            return null;
        }
    }

    // ==================== HELPERS ====================

    private void SetRunningState(bool isRunning, bool isCampaign)
    {
        _isRunning = isRunning;
        _isCampaignRunning = isRunning && isCampaign;

        StartBenchmarkButton.IsEnabled = !isRunning;
        StartReasoningSweepButton.IsEnabled = !isRunning;
        LoadModelsButton.IsEnabled = !isRunning;
        AbortRunButton.IsEnabled = isRunning;

        StartCampaignButton.IsEnabled = !isRunning;
        ConnectAutoTunerButton.IsEnabled = !isRunning;
        StopCampaignAfterRunButton.IsEnabled = _isCampaignRunning;
        AbortCampaignButton.IsEnabled = _isCampaignRunning;
    }

    private bool TryBuildBenchmarkOptions(bool requireModel, out BenchmarkOptions? options, out string? error)
    {
        options = null;
        error = null;
        var inv = CultureInfo.InvariantCulture;

        var serverUrl = ServerUrlTextBox.Text.Trim();
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "Bitte eine gültige HTTP/HTTPS Server-URL angeben.";
            return false;
        }

        var model = ModelComboBox.Text?.Trim() ?? string.Empty;
        if (requireModel && string.IsNullOrWhiteSpace(model))
        {
            error = "Bitte ein Modell auswählen oder eingeben (oder 'Modelle laden' klicken).";
            return false;
        }

        if (!int.TryParse(OptSeedTextBox.Text.Trim(), NumberStyles.Integer, inv, out var seed))
        {
            error = "Ungültiger Seed (ganze Zahl erwartet).";
            return false;
        }

        if (!int.TryParse(OptRepeatsTextBox.Text.Trim(), NumberStyles.Integer, inv, out var repeats) || repeats < 1)
        {
            error = "Durchläufe muss eine ganze Zahl >= 1 sein.";
            return false;
        }

        if (!int.TryParse(OptMaxTokensTextBox.Text.Trim(), NumberStyles.Integer, inv, out var maxTokens) || maxTokens == 0)
        {
            error = "Max Tokens muss -1 (unbegrenzt) oder > 0 sein.";
            return false;
        }

        if (!int.TryParse(OptTimeoutTextBox.Text.Trim(), NumberStyles.Integer, inv, out var timeoutSec) || timeoutSec <= 0)
        {
            error = "Timeout (s) muss > 0 sein.";
            return false;
        }

        if (!int.TryParse(OptHeadroomTextBox.Text.Trim(), NumberStyles.Integer, inv, out var headroom) || headroom <= 0)
        {
            error = "RULER Headroom (Tok) muss > 0 sein.";
            return false;
        }

        int? budgetTokens = null;
        var rawBudget = OptReasoningBudgetTextBox.Text.Trim();
        if (!string.IsNullOrEmpty(rawBudget))
        {
            if (!int.TryParse(rawBudget, NumberStyles.Integer, inv, out var parsedBudget) || parsedBudget < 0)
            {
                error = "Reasoning-Budget muss >= 0 oder leer sein.";
                return false;
            }
            budgetTokens = parsedBudget;
        }

        var checkedTiers = CollectCheckedRulerTiers();
        if (checkedTiers.Count == 0)
        {
            error = "Bitte mindestens eine RULER Kontext-Stufe (32k–512k) unter 'Optionen' aktivieren.";
            return false;
        }

        if (!TryParseOptionalDouble(OptTempTextBox.Text, out var temp, out var tempErr))
        {
            error = $"Ungültiger Temp-Wert: {tempErr}";
            return false;
        }

        if (!TryParseOptionalDouble(OptTopPTextBox.Text, out var topP, out var topPErr))
        {
            error = $"Ungültiger Top-P-Wert: {topPErr}";
            return false;
        }

        if (!TryParseOptionalDouble(OptMinPTextBox.Text, out var minP, out var minPErr))
        {
            error = $"Ungültiger Min-P-Wert: {minPErr}";
            return false;
        }

        SamplerOverrides? sampling = null;
        if (temp.HasValue || topP.HasValue || minP.HasValue)
        {
            sampling = new SamplerOverrides
            {
                Temperature = temp,
                TopP = topP,
                MinP = minP
            };
        }

        var profile = GetSelectedComboValue(ProfileComboBox, SuiteProfileKind.OfficialFull);
        var reasoning = GetSelectedComboValue(ReasoningComboBox, "default");
        var enabledPillars = profile switch
        {
            SuiteProfileKind.CodeOnly => new[] { PillarId.CodeHybrid },
            SuiteProfileKind.RulerOnly => new[] { PillarId.RulerCtx },
            SuiteProfileKind.BfclOnly => new[] { PillarId.BfclTools },
            SuiteProfileKind.OneShotOnly => new[] { PillarId.OneShotRepo },
            SuiteProfileKind.BidiPerturbOnly => new[] { PillarId.BidiPerturb },
            _ => PillarId.All
        };

        var quickCanon = new[] { 32_768, 131_072, 430_080 };
        var quickTiers = checkedTiers.Where(t => quickCanon.Contains(t)).ToList();
        if (quickTiers.Count == 0)
        {
            quickTiers = checkedTiers.ToList();
        }

        options = new BenchmarkOptions
        {
            ServerUrl = serverUrl,
            ServerApiKey = string.IsNullOrWhiteSpace(OptApiKeyTextBox.Text) ? null : OptApiKeyTextBox.Text.Trim(),
            Model = string.IsNullOrWhiteSpace(model) ? "autotuner-campaign" : model,
            SuiteProfile = profile,
            EnabledPillars = enabledPillars,
            RulerTiers = checkedTiers,
            QuickRulerTiers = quickTiers,
            RulerHeadroomTokens = headroom,
            MaxTokens = maxTokens,
            TimeoutSeconds = timeoutSec,
            Seed = seed,
            Repeats = repeats,
            DisableThinking = string.Equals(ReasoningLevel.Normalize(reasoning), "off", StringComparison.Ordinal),
            ReasoningEffort = ReasoningLevel.Normalize(reasoning),
            ReasoningBudgetTokens = budgetTokens,
            ReasoningSweepLevels = CollectCheckedOptionReasoningSweepLevels(),
            AbortOnLoop = OptLoopGuardCheck.IsChecked == true,
            AbortOnReasoningLoop = OptReasoningLoopGuardCheck.IsChecked == true,
            QuantOverride = string.IsNullOrWhiteSpace(OptQuantOverrideTextBox.Text) ? null : OptQuantOverrideTextBox.Text.Trim(),
            AssetDirectory = _paths.AssetRoot,
            ArchiveDirectory = _paths.ArchiveRoot,
            Sampling = sampling,
            ProbeRuntime = true,
            ToolchainOverride = _toolchain
        };

        return true;
    }

    private List<int> CollectCheckedRulerTiers()
    {
        var tiers = new List<int>();
        if (OptTier32kCheck.IsChecked == true) tiers.Add(32_768);
        if (OptTier64kCheck.IsChecked == true) tiers.Add(65_536);
        if (OptTier128kCheck.IsChecked == true) tiers.Add(131_072);
        if (OptTier256kCheck.IsChecked == true) tiers.Add(262_144);
        if (OptTier420kCheck.IsChecked == true) tiers.Add(430_080);
        if (OptTier512kCheck.IsChecked == true) tiers.Add(524_288);
        return tiers;
    }

    private List<string> CollectCheckedOptionReasoningSweepLevels()
    {
        var list = new List<string>();
        if (OptReasonOffCheck.IsChecked == true) list.Add("off");
        if (OptReasonMinimalCheck.IsChecked == true) list.Add("minimal");
        if (OptReasonLowCheck.IsChecked == true) list.Add("low");
        if (OptReasonMediumCheck.IsChecked == true) list.Add("medium");
        if (OptReasonHighCheck.IsChecked == true) list.Add("high");
        if (OptReasonXHighCheck.IsChecked == true) list.Add("xhigh");
        return list;
    }

    private List<string> CollectCheckedCampaignReasoningLevels()
    {
        var list = new List<string>();
        if (CampReasonDefaultCheck.IsChecked == true) list.Add("default");
        if (CampReasonOffCheck.IsChecked == true) list.Add("off");
        if (CampReasonMinimalCheck.IsChecked == true) list.Add("minimal");
        if (CampReasonLowCheck.IsChecked == true) list.Add("low");
        if (CampReasonMediumCheck.IsChecked == true) list.Add("medium");
        if (CampReasonHighCheck.IsChecked == true) list.Add("high");
        if (CampReasonXHighCheck.IsChecked == true) list.Add("xhigh");
        if (list.Count == 0) list.Add("default");
        return list;
    }

    private List<string> CollectCheckedCampaignKvModes()
    {
        var list = new List<string>();
        if (CampKvDefaultCheck.IsChecked == true) list.Add("default");
        if (CampKvF16Check.IsChecked == true) list.Add("f16");
        if (CampKvQ8Check.IsChecked == true) list.Add("q8_0");
        if (CampKvQ4Check.IsChecked == true) list.Add("q4_0");
        if (list.Count == 0) list.Add("default");
        return list;
    }

    private static bool TryParseOptionalDouble(string? raw, out double? value, out string? error)
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var normalized = raw.Trim().Replace(',', '.');
        if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed))
        {
            value = parsed;
            return true;
        }

        error = $"'{raw}' ist keine gültige Zahl.";
        return false;
    }

    private static SuiteProfileKind ParseSuiteProfileKey(string? key) => (key ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "quick" or "quickscreening" => SuiteProfileKind.QuickScreening,
        "code" or "codeonly" => SuiteProfileKind.CodeOnly,
        "ruler" or "ruleronly" => SuiteProfileKind.RulerOnly,
        "bfcl" or "bfclonly" => SuiteProfileKind.BfclOnly,
        "oneshot" or "oneshotonly" => SuiteProfileKind.OneShotOnly,
        "bidi" or "bidionly" or "bidi_perturb" => SuiteProfileKind.BidiPerturbOnly,
        _ => SuiteProfileKind.OfficialFull
    };

    private static string ToSuiteProfileKey(SuiteProfileKind kind) => kind switch
    {
        SuiteProfileKind.QuickScreening => "quick",
        SuiteProfileKind.CodeOnly => "code",
        SuiteProfileKind.RulerOnly => "ruler",
        SuiteProfileKind.BfclOnly => "bfcl",
        SuiteProfileKind.OneShotOnly => "oneshot",
        SuiteProfileKind.BidiPerturbOnly => "bidi",
        _ => "full"
    };

    private static void SelectComboOption<T>(ComboBox combo, T target)
    {
        if (combo.ItemsSource is IEnumerable<ComboOption<T>> items)
        {
            var idx = 0;
            foreach (var item in items)
            {
                if (EqualityComparer<T>.Default.Equals(item.Value, target))
                {
                    combo.SelectedIndex = idx;
                    return;
                }
                idx++;
            }
        }
    }

    private static T GetSelectedComboValue<T>(ComboBox combo, T fallback)
        => combo.SelectedItem is ComboOption<T> opt ? opt.Value : fallback;

    private sealed class QueuedProgress<T>(ConcurrentQueue<T> queue) : IProgress<T>
    {
        public void Report(T value) => queue.Enqueue(value);
    }
}

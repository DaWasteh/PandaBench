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
using System.Windows.Media.Imaging;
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
    private readonly Dictionary<string, LocalStaticHttpServer> _oneShotPreviewServers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<OneShotStudioTaskItem> _oneShotTaskItems = [];
    private readonly ObservableCollection<OneShotRubricRow> _oneShotRubricRows = [];

    private List<ArchivedRunRecord> _archiveRecords = [];
    private List<ServerModelInfo> _loadedServerModels = [];
    private LoadedSuite? _cachedSuite;
    private ServerRuntimeInfo? _probedRuntime;
    private ToolchainInventory? _toolchain;
    private CancellationTokenSource? _manualAbortCts;
    private string? _activeOverviewRecordId;
    private int _archiveReloadGeneration;
    private bool _isRefreshingOneShotTasks;
    private string? _lastStudioDisplayedKey;

    private const int WmMouseHWheel = 0x020E;

    private static readonly Dictionary<string, double> DefaultOverviewColumnWidths = new(StringComparer.Ordinal)
    {
        ["#"] = 48,
        ["Item"] = 112,
        ["Säule"] = 130,
        ["Stufe"] = 140,
        ["Reason."] = 72,
        ["Status"] = 104,
        ["Score %"] = 76,
        ["Think-Tok"] = 84,
        ["Dauer"] = 74
    };

    private IntPtr _hIconSmall;
    private IntPtr _hIconBig;
    private HwndSource? _hwndSource;
    private bool _overviewColumnsInitialized;
    private Dictionary<string, double>? _savedOverviewColumnWidths;
    private bool _isInitializing = true;
    private bool _isRunning;
    private bool _isCampaignRunning;
    private bool _isUpdatingManualSliders;
    private bool _backgroundMaterializationStarted;
    private volatile bool _stopAfterCurrentRun;
    private bool _consoleInThinkingBlock;
    private bool _defaultScopeAutoInitialized;
    private bool _userManuallySelectedArchiveScope;
    private FileSystemWatcher? _archiveWatcher;
    private DispatcherTimer? _archiveWatchDebounceTimer;
    private int _activeRunExpectedTotalItems;
    private int _activeRunCompletedCount;

    public MainWindow(AppSettingsStore settingsStore, AppSettings initialSettings)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        ArgumentNullException.ThrowIfNull(initialSettings);

        _paths = ResolvePathsSafe();

        InitializeComponent();

        LiveTasksDataGrid.ItemsSource = _liveTaskRows;
        OneShotTasksListBox.ItemsSource = _oneShotTaskItems;
        OneShotRubricItemsControl.ItemsSource = _oneShotRubricRows;
        ArchiveLeaderboardDataGrid.ItemsSource = _leaderboardRows;
        ReasoningEfficiencyDataGrid.ItemsSource = _reasoningEffRows;
        PairPillarDataGrid.ItemsSource = _pairPillarRows;
        PairItemDiffDataGrid.ItemsSource = _pairItemDiffRows;
        CampaignModelsItemsControl.ItemsSource = _campaignModels;
        CampaignRuntimesItemsControl.ItemsSource = _campaignRuntimes;
        CampaignMatrixDataGrid.ItemsSource = _campaignMatrixRows;

        foreach (var grid in new[]
        {
            LiveTasksDataGrid,
            ArchiveLeaderboardDataGrid,
            ReasoningEfficiencyDataGrid,
            PairPillarDataGrid,
            PairItemDiffDataGrid,
            CampaignMatrixDataGrid
        })
        {
            grid.PreviewMouseWheel += DataGrid_PreviewMouseWheel;
        }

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
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProcHorizontalWheel);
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
        _archiveWatchDebounceTimer?.Stop();
        if (_archiveWatcher is not null)
        {
            _archiveWatcher.EnableRaisingEvents = false;
            _archiveWatcher.Dispose();
            _archiveWatcher = null;
        }
        _shutdownCts.Cancel();

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProcHorizontalWheel);
            _hwndSource = null;
        }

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
        foreach (var server in _oneShotPreviewServers.Values)
        {
            try
            {
                server.Dispose();
            }
            catch
            {
                // Best-effort cleanup of local preview HTTP servers.
            }
        }
        _oneShotPreviewServers.Clear();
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

            RefreshChartsAndCohorts();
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
        try
        {
            await Task.Run(() => ArchiveStore.SyncRepositorySeedToUserPool(_paths), _shutdownCts.Token);
            var repoSync = await Task.Run(() => ArchiveStore.SyncUserPoolToRepositoryArchive(_paths), _shutdownCts.Token);
            if (repoSync.ExportedRecords > 0 || repoSync.UpdatedRecords > 0)
            {
                AppendConsoleLine(
                    $"[ARCHIV] Repository-Archiv synchronisiert: {repoSync.ExportedRecords} neue(r) Lauf/Läufe, {repoSync.UpdatedRecords} aktualisiert -> archive/");
            }
        }
        catch
        {
            // Non-fatal: repository archive sync is best-effort only.
        }

        var toolchainTask = DiscoverToolchainAsync();
        var archiveTask = ReloadArchiveAsync(autoSelectDefaultScope: true, prefillOverviewFromLatest: true);
        await Task.WhenAll(toolchainTask, archiveTask);

        StartArchiveFileWatcher();

        if (!_backgroundMaterializationStarted)
        {
            _backgroundMaterializationStarted = true;
            _ = MaterializeArchiveOneShotsInBackgroundAsync();
        }
    }

    private void StartArchiveFileWatcher()
    {
        if (_archiveWatcher is not null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_paths.ArchiveRoot);
            _archiveWatchDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _archiveWatchDebounceTimer.Tick += async (_, _) =>
            {
                _archiveWatchDebounceTimer.Stop();
                if (_shutdownCts.IsCancellationRequested)
                {
                    return;
                }

                _loadedDiskRunsByRecordId.Clear();
                await ReloadArchiveAsync(
                    autoSelectDefaultScope: false,
                    prefillOverviewFromLatest: false,
                    preserveStudioReviewEdits: true);
            };

            void OnArchiveFileChanged(object sender, FileSystemEventArgs e)
            {
                if (_shutdownCts.IsCancellationRequested)
                {
                    return;
                }

                var fullPath = e.FullPath ?? string.Empty;
                if (fullPath.Contains("_reports", StringComparison.OrdinalIgnoreCase)
                    || fullPath.Contains(".tmp-", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (_shutdownCts.IsCancellationRequested || _archiveWatchDebounceTimer is null)
                    {
                        return;
                    }

                    _archiveWatchDebounceTimer.Stop();
                    _archiveWatchDebounceTimer.Start();
                });
            }

            var watcher = new FileSystemWatcher(_paths.ArchiveRoot, "*.json")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime
            };
            watcher.Created += OnArchiveFileChanged;
            watcher.Changed += OnArchiveFileChanged;
            watcher.Renamed += (s, e) => OnArchiveFileChanged(s, e);
            watcher.EnableRaisingEvents = true;
            _archiveWatcher = watcher;
        }
        catch
        {
            // Best-effort live archive watcher; manual Reload button always remains available.
        }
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
            new(SuiteProfileKind.OfficialFull, "Official Full (98)"),
            new(SuiteProfileKind.QuickScreening, "Quick Screening (44)"),
            new(SuiteProfileKind.CodeOnly, "Code Hybrid (16)"),
            new(SuiteProfileKind.RulerOnly, "RULER 32k–1M (32)"),
            new(SuiteProfileKind.BfclOnly, "BFCL Tools (24)"),
            new(SuiteProfileKind.OneShotOnly, "One-Shot Repo (6)"),
            new(SuiteProfileKind.BidiPerturbOnly, "Bidi & Perturbation (16)"),
            new(SuiteProfileKind.AgenticHarnessOnly, "Agentic Harness (4)")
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
            new(524_288, "512k (524288)"),
            new(786_432, "768k (786432)"),
            new(1_048_576, "1M (1048576)")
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

        _savedOverviewColumnWidths = settings.OverviewColumnWidths;
        ApplySavedOverviewColumnWidths(_savedOverviewColumnWidths);
        _overviewColumnsInitialized = true;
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
            LastSelectedModel = string.IsNullOrWhiteSpace(modelText) ? current.LastSelectedModel : modelText,
            OverviewColumnWidths = CaptureOverviewColumnWidths(current.OverviewColumnWidths)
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
        string? selectRecordId = null,
        bool preserveStudioReviewEdits = false)
    {
        try
        {
            var reloadGen = ++_archiveReloadGeneration;
            var records = await Task.Run(() =>
            {
                var warnings = new List<string>();
                return ArchiveStore.LoadAll(_paths, warnings).ToList();
            }, _shutdownCts.Token);

            if (reloadGen != _archiveReloadGeneration)
            {
                return;
            }

            _archiveRecords = records;

            if (!_userManuallySelectedArchiveScope && (autoSelectDefaultScope || _defaultScopeAutoInitialized))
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
            RefreshOneShotStudioRunSelectors(selectRecordId, preserveStudioReviewEdits);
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
        if (records.Any(r => !r.IsHistoricalImport && !r.IsComplete && (r.Items.Count > 0 || r.PillarScores.Count > 0)))
        {
            return ComparisonScope.AllRuns;
        }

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
                        if (msg.StartsWith("Checkpoint saved after pillar 'oneshot_repo'", StringComparison.OrdinalIgnoreCase))
                        {
                            _loadedDiskRunsByRecordId.Clear();
                            _ = ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false, selectRecordId: null, preserveStudioReviewEdits: true);
                        }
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
            SuiteProfileKind.OfficialFull => 16 + tierCount * 4 + 24 + 6 + 16 + 4,
            SuiteProfileKind.QuickScreening => 6 + quickTierCount * 4 + 8 + 6 + 8 + 4,
            SuiteProfileKind.CodeOnly => 16,
            SuiteProfileKind.RulerOnly => tierCount * 4,
            SuiteProfileKind.BfclOnly => 24,
            SuiteProfileKind.OneShotOnly => 6,
            SuiteProfileKind.BidiPerturbOnly => 16,
            SuiteProfileKind.AgenticHarnessOnly => 4,
            _ => 98
        };
    }

    private void HandleLiveItemCompleted(PillarItemResult item, string reasoningHint)
    {
        _liveCompletedItems.Add(item);
        _liveTaskRows.Add(LiveTaskRow.FromPillarItem(item, reasoningHint, _liveTaskRows.Count + 1));

        _activeRunCompletedCount++;
        var pct = Math.Min(99.0, (_activeRunCompletedCount / (double)Math.Max(1, _activeRunExpectedTotalItems)) * 100.0);
        RunProgressBar.Value = pct;

        if (_liveTaskRows.Count > 0)
        {
            LiveTasksDataGrid.ScrollIntoView(_liveTaskRows[^1]);
        }

        UpdateLivePartialKpis(_liveCompletedItems, reasoningHint);

        // BenchmarkRunner persists each completed task to run_result.json + archive before invoking
        // itemCompleted; refresh the in-memory archive view so One-Shot Studio and Raw Outputs
        // immediately expose the finished task without waiting for the entire pillar.
        _loadedDiskRunsByRecordId.Clear();
        _ = ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false, selectRecordId: null, preserveStudioReviewEdits: true);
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
        var agenticItems = items.Where(i => string.Equals(i.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase)).ToList();

        var activeScores = new List<long>();
        if (codeItems.Count > 0)
        {
            var s = PillarAvg(PillarId.CodeHybrid);
            activeScores.Add(s);
            KpiCodeValue.Text = LiveTaskRow.FormatPct(s);
            KpiCodeProgress.Value = Math.Clamp(s / 100.0, 0.0, 100.0);
            KpiCodeSub.Text = $"{codeItems.Count(i => i.Passed)}/{codeItems.Count} bestanden · Compiled {codeItems.Count(i => i.Compiled)}/{codeItems.Count}";
        }

        if (rulerItems.Count > 0)
        {
            var s = PillarAvg(PillarId.RulerCtx);
            activeScores.Add(s);
            KpiRulerValue.Text = LiveTaskRow.FormatPct(s);
            KpiRulerProgress.Value = Math.Clamp(s / 100.0, 0.0, 100.0);
            KpiRulerSub.Text = $"{rulerItems.Count(i => !i.SkippedDueToContextLimit)} ausgef. · {rulerItems.Count(i => i.SkippedDueToContextLimit)} Ctx-Skip";
        }

        if (bfclItems.Count > 0)
        {
            var s = PillarAvg(PillarId.BfclTools);
            activeScores.Add(s);
            KpiBfclValue.Text = LiveTaskRow.FormatPct(s);
            KpiBfclProgress.Value = Math.Clamp(s / 100.0, 0.0, 100.0);
            KpiBfclSub.Text = $"{bfclItems.Count(i => i.Passed)}/{bfclItems.Count} bestanden";
        }

        if (oneshotItems.Count > 0)
        {
            var s = PillarAvg(PillarId.OneShotRepo);
            activeScores.Add(s);
            KpiOneShotValue.Text = LiveTaskRow.FormatPct(s);
            KpiOneShotProgress.Value = Math.Clamp(s / 100.0, 0.0, 100.0);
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
            KpiBidiProgress.Value = Math.Clamp(s / 100.0, 0.0, 100.0);
            KpiBidiSub.Text = $"Fwd {(ScoringKernel.CanonicalForwardBps(outcomes) / 100.0).ToString("0.0", inv)}% · TrueFlip {(ScoringKernel.CondFlipSensitivityBps(outcomes) / 100.0).ToString("0.0", inv)}% · FFlip {(ScoringKernel.CondFalseFlipRateBps(outcomes) / 100.0).ToString("0.0", inv)}%";
        }

        if (agenticItems.Count > 0)
        {
            var s = PillarAvg(PillarId.AgenticHarness);
            activeScores.Add(s);
            KpiAgenticValue.Text = LiveTaskRow.FormatPct(s);
            KpiAgenticProgress.Value = Math.Clamp(s / 100.0, 0.0, 100.0);
            var verifCount = agenticItems.Count(i => i.Metadata.TryGetValue("selfVerified", out var sv) && sv == "true");
            KpiAgenticSub.Text = $"Comp {agenticItems.Count(i => i.Compiled)}/{agenticItems.Count} · Verif {verifCount}/{agenticItems.Count}";
        }

        if (activeScores.Count > 0)
        {
            var harm = ScoringKernel.HarmonicCompositeBps(activeScores);
            var arith = ScoringKernel.ArithmeticCompositeBps(activeScores);
            KpiCompositeValue.Text = LiveTaskRow.FormatPct(harm);
            KpiCompositeProgress.Value = Math.Clamp(harm / 100.0, 0.0, 100.0);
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
            KpiRuntimeShareProgress.Value = Math.Clamp(share / 100.0, 0.0, 100.0);
            KpiRuntimeSub.Text = $"{meanThink.ToString("N0", inv)} Think-Tok/Task · Share {LiveTaskRow.FormatPct(share)} · {genStr}";
        }
    }

    private void ResetKpiCards(string placeholder)
    {
        KpiCompositeValue.Text = placeholder;
        KpiCompositeProgress.Value = 0;
        KpiCompositeSub.Text = "Arithm. — · Pass 95% CI [—]";
        KpiCodeValue.Text = "—";
        KpiCodeProgress.Value = 0;
        KpiCodeSub.Text = "Pass@1 — / Pass@2 — · Comp —";
        KpiRulerValue.Text = "—";
        KpiRulerProgress.Value = 0;
        KpiRulerSub.Text = "100k+ — · Eff. — · Knee —";
        KpiBfclValue.Text = "—";
        KpiBfclProgress.Value = 0;
        KpiBfclSub.Text = "Nat — / Fallb — · Abst —";
        KpiOneShotValue.Text = "—";
        KpiOneShotProgress.Value = 0;
        KpiOneShotSub.Text = "Clean — · Neg.-Gates —";
        KpiBidiValue.Text = "—";
        KpiBidiProgress.Value = 0;
        KpiBidiSub.Text = "Canon — · TrueFlip — · FFlip —";
        KpiAgenticValue.Text = "—";
        KpiAgenticProgress.Value = 0;
        KpiAgenticSub.Text = "Comp — · Verif — · Swarm —";
        KpiRuntimeValue.Text = "—";
        KpiRuntimeShareProgress.Value = 0;
        KpiRuntimeSub.Text = "Think-Tok — · Share — · KV —";
    }

    private void DisplayFullRunInOverview(BenchmarkRunResult run, bool isArchivePreview)
    {
        _activeOverviewRecordId = run.RecordId;
        var inv = CultureInfo.InvariantCulture;
        var statusTag = isArchivePreview ? "Archiv" : (run.IsOfficialComparable ? "Offiziell" : (run.IsComplete ? "Vollständig" : "Unvollständig"));

        KpiCompositeValue.Text = LiveTaskRow.FormatPct(run.CompositeHarmonicBps);
        KpiCompositeProgress.Value = Math.Clamp(run.CompositeHarmonicBps / 100.0, 0.0, 100.0);
        KpiCompositeSub.Text = $"Arithm. {LiveTaskRow.FormatPct(run.CompositeArithmeticBps)} · Pass 95% CI [{(run.CompositeWilsonLowerBps / 100.0).ToString("0.0", inv)}–{(run.CompositeWilsonUpperBps / 100.0).ToString("0.0", inv)}%] · {statusTag}";

        if (run.Pillars.TryGetValue(PillarId.CodeHybrid, out var codeP))
        {
            KpiCodeValue.Text = LiveTaskRow.FormatPct(codeP.ScoreBps);
            KpiCodeProgress.Value = Math.Clamp(codeP.ScoreBps / 100.0, 0.0, 100.0);
            var cd = run.CodeDiagnostics;
            KpiCodeSub.Text = cd is not null
                ? $"Pass@1 {(cd.PassAt1Bps / 100.0).ToString("0.0", inv)}% / Pass@2 {(cd.PassAt2Bps / 100.0).ToString("0.0", inv)}% · Compiled {cd.CompiledCount}/{cd.TotalItems}"
                : $"{codeP.PassedItems}/{codeP.ExecutedItems} bestanden";
        }
        else
        {
            KpiCodeValue.Text = "—";
            KpiCodeProgress.Value = 0;
            KpiCodeSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.RulerCtx, out var rulerP))
        {
            KpiRulerValue.Text = LiveTaskRow.FormatPct(rulerP.ScoreBps);
            KpiRulerProgress.Value = Math.Clamp(rulerP.ScoreBps / 100.0, 0.0, 100.0);
            var rd = run.RulerDiagnostics;
            KpiRulerSub.Text = rd is not null
                ? $"100k+ {(rd.Working100kPlusBps / 100.0).ToString("0.0", inv)}% · Eff. {rd.EffectiveContextK}k · Knee {(rd.DegradationKneeK > 0 ? $"{rd.DegradationKneeK}k" : "keins")}"
                : $"{rulerP.ExecutedItems} ausgef. · {rulerP.SkippedItems} Skip";
        }
        else
        {
            KpiRulerValue.Text = "—";
            KpiRulerProgress.Value = 0;
            KpiRulerSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.BfclTools, out var bfclP))
        {
            KpiBfclValue.Text = LiveTaskRow.FormatPct(bfclP.ScoreBps);
            KpiBfclProgress.Value = Math.Clamp(bfclP.ScoreBps / 100.0, 0.0, 100.0);
            var bd = run.BfclDiagnostics;
            KpiBfclSub.Text = bd is not null
                ? $"Nat {bd.NativeToolCallItems} / Fallb {bd.TextFallbackToolCallItems} · Abst {bd.AbstentionPassCount}/{bd.AbstentionTotalCount}"
                : $"{bfclP.PassedItems}/{bfclP.ExecutedItems} bestanden";
        }
        else
        {
            KpiBfclValue.Text = "—";
            KpiBfclProgress.Value = 0;
            KpiBfclSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.OneShotRepo, out var oneP))
        {
            var od = run.OneShotDiagnostics?.WithRecalculatedScores();
            if (od is not null && od.ManualReviewedCount > 0)
            {
                KpiOneShotValue.Text = $"★ {LiveTaskRow.FormatPct(od.HumanPreferredPillarScoreBps)}";
                KpiOneShotProgress.Value = Math.Clamp(od.HumanPreferredPillarScoreBps / 100.0, 0.0, 100.0);
                KpiOneShotSub.Text = $"Auto {(od.PillarScoreBps / 100.0).ToString("0.0", inv)}% · Manuell {od.ManualReviewedCount}/{od.TotalItems} ★ · Clean {od.CleanPassCount}/{od.TotalItems}";
            }
            else
            {
                KpiOneShotValue.Text = LiveTaskRow.FormatPct(oneP.ScoreBps);
                KpiOneShotProgress.Value = Math.Clamp(oneP.ScoreBps / 100.0, 0.0, 100.0);
                KpiOneShotSub.Text = od is not null
                    ? $"Clean {od.CleanPassCount}/{od.TotalItems} · Neg.-Gates {od.NegativeConstraintViolationCount}"
                    : $"{oneP.PassedItems}/{oneP.ExecutedItems} bestanden";
            }
        }
        else
        {
            KpiOneShotValue.Text = "—";
            KpiOneShotProgress.Value = 0;
            KpiOneShotSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.BidiPerturb, out var bidiP))
        {
            KpiBidiValue.Text = LiveTaskRow.FormatPct(bidiP.ScoreBps);
            KpiBidiProgress.Value = Math.Clamp(bidiP.ScoreBps / 100.0, 0.0, 100.0);
            var bd = run.BidiPerturbDiagnostics;
            KpiBidiSub.Text = bd is not null
                ? $"Fwd {(bd.CanonicalForwardBps / 100.0).ToString("0.0", inv)}% · Flip {(bd.CondFlipSensitivityBps / 100.0).ToString("0.0", inv)}% · FFlip {(bd.CondFalseFlipRateBps / 100.0).ToString("0.0", inv)}%"
                : $"{bidiP.PassedItems}/{bidiP.ExecutedItems} Quartette";
        }
        else
        {
            KpiBidiValue.Text = "—";
            KpiBidiProgress.Value = 0;
            KpiBidiSub.Text = "Nicht im Profil enthalten";
        }

        if (run.Pillars.TryGetValue(PillarId.AgenticHarness, out var agP))
        {
            var ad = run.AgenticDiagnostics?.WithRecalculatedScores();
            var effAg = ad is not null && ad.ManualReviewedCount > 0 ? ad.HumanPreferredPillarScoreBps : agP.ScoreBps;
            KpiAgenticValue.Text = ad is not null && ad.ManualReviewedCount > 0
                ? $"{LiveTaskRow.FormatPct(effAg)} ★"
                : LiveTaskRow.FormatPct(effAg);
            KpiAgenticProgress.Value = Math.Clamp(effAg / 100.0, 0.0, 100.0);
            KpiAgenticSub.Text = ad is not null
                ? (ad.ManualReviewedCount > 0
                    ? $"Auto {LiveTaskRow.FormatPct(ad.PillarScoreBps)} · ★ {ad.ManualReviewedCount}/{ad.TotalTasks} · Verif {(ad.SelfVerifiedRateBps / 100.0).ToString("0.0", inv)}%"
                    : $"Comp {ad.CompiledCount}/{ad.TotalTasks} · Verif {(ad.SelfVerifiedRateBps / 100.0).ToString("0.0", inv)}%{(ad.SwarmTaskCount > 0 ? $" · np={ad.SwarmActiveParallelSlots} {ad.SwarmConcurrencyFactor.ToString("0.0", inv)}×" : string.Empty)}")
                : $"{agP.PassedItems}/{agP.ExecutedItems} bestanden";
        }
        else
        {
            KpiAgenticValue.Text = "—";
            KpiAgenticProgress.Value = 0;
            KpiAgenticSub.Text = "Nicht im Profil enthalten";
        }

        var genVals = run.AllItemsSorted.Where(i => !i.SkippedDueToContextLimit && i.GenTokPerSec is > 0).Select(i => i.GenTokPerSec!.Value).ToList();
        var genText = genVals.Count > 0 ? $"{genVals.Average().ToString("0.0", inv)} tok/s" : "— tok/s";
        var ra = run.ReasoningAnalytics;
        KpiRuntimeValue.Text = run.EffectiveReasoningLevel;
        KpiRuntimeShareProgress.Value = Math.Clamp(ra.ThinkingTokenShareBps / 100.0, 0.0, 100.0);
        KpiRuntimeSub.Text = $"{ra.MeanThinkingTokensPerItem.ToString("N0", inv)} Think-Tok/Task · Share {(ra.ThinkingTokenShareBps / 100.0).ToString("0.0", inv)}% · KV {run.ServerMetadata.KvCacheKey} · {RuntimeKeys.DisplayBackend(run.ServerMetadata.Backend)} · {genText}";

        _liveTaskRows.Clear();
        var seq = 0;
        foreach (var item in run.AllItemsSorted)
        {
            _liveTaskRows.Add(LiveTaskRow.FromPillarItem(item, run.EffectiveReasoningLevel, ++seq));
        }

        ActiveRunContextLabel.Text = $"{(isArchivePreview ? "Archiv: " : "")}{run.ModelIdentity.DisplayLabel} · [{run.EffectiveReasoningLevel}] · KV {run.ServerMetadata.KvCacheKey} · {run.ServerMetadata.FormatContextSummary()}";
        UpdateSubBreakdowns(run);
    }

    private async Task DisplayArchivedRunInOverviewAsync(ArchivedRunRecord rec)
    {
        _activeOverviewRecordId = rec.RecordId;
        var fullRun = await ResolveFullRunAsync(rec);
        if (fullRun is not null)
        {
            if (rec.OneShotDiagnostics is not null)
            {
                fullRun.OneShotDiagnostics = rec.OneShotDiagnostics;
            }
            DisplayFullRunInOverview(fullRun, isArchivePreview: true);
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        var statusTag = rec.IsOfficialComparable ? "Offiziell (Archiv)" : (rec.IsComplete ? "Vollständig (Archiv)" : "Unvollständig (Archiv)");
        KpiCompositeValue.Text = LiveTaskRow.FormatPct(rec.CompositeHarmonicBps);
        KpiCompositeProgress.Value = Math.Clamp(rec.CompositeHarmonicBps / 100.0, 0.0, 100.0);
        KpiCompositeSub.Text = $"Arithm. {LiveTaskRow.FormatPct(rec.CompositeArithmeticBps)} · Pass 95% CI [{(rec.CompositeWilsonLowerBps / 100.0).ToString("0.0", inv)}–{(rec.CompositeWilsonUpperBps / 100.0).ToString("0.0", inv)}%] · {statusTag}";

        if (rec.PillarScores.TryGetValue(PillarId.CodeHybrid, out var codeP))
        {
            KpiCodeValue.Text = LiveTaskRow.FormatPct(codeP.ScoreBps);
            KpiCodeProgress.Value = Math.Clamp(codeP.ScoreBps / 100.0, 0.0, 100.0);
            var cd = rec.CodeDiagnostics;
            KpiCodeSub.Text = cd is not null
                ? $"Pass@1 {(cd.PassAt1Bps / 100.0).ToString("0.0", inv)}% / Pass@2 {(cd.PassAt2Bps / 100.0).ToString("0.0", inv)}% · Compiled {cd.CompiledCount}/{cd.TotalItems}"
                : $"{codeP.PassedItems}/{codeP.ExecutedItems} bestanden";
        }
        else
        {
            KpiCodeValue.Text = "—";
            KpiCodeProgress.Value = 0;
            KpiCodeSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.RulerCtx, out var rulerP))
        {
            KpiRulerValue.Text = LiveTaskRow.FormatPct(rulerP.ScoreBps);
            KpiRulerProgress.Value = Math.Clamp(rulerP.ScoreBps / 100.0, 0.0, 100.0);
            var rd = rec.RulerDiagnostics;
            KpiRulerSub.Text = rd is not null
                ? $"100k+ {(rd.Working100kPlusBps / 100.0).ToString("0.0", inv)}% · Eff. {rd.EffectiveContextK}k · Knee {(rd.DegradationKneeK > 0 ? $"{rd.DegradationKneeK}k" : "keins")}"
                : $"{rulerP.ExecutedItems} ausgef. · {rulerP.SkippedItems} Skip";
        }
        else
        {
            KpiRulerValue.Text = "—";
            KpiRulerProgress.Value = 0;
            KpiRulerSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.BfclTools, out var bfclP))
        {
            KpiBfclValue.Text = LiveTaskRow.FormatPct(bfclP.ScoreBps);
            KpiBfclProgress.Value = Math.Clamp(bfclP.ScoreBps / 100.0, 0.0, 100.0);
            var bd = rec.BfclDiagnostics;
            KpiBfclSub.Text = bd is not null
                ? $"Nat {bd.NativeToolCallItems} / Fallb {bd.TextFallbackToolCallItems} · Abst {bd.AbstentionPassCount}/{bd.AbstentionTotalCount}"
                : $"{bfclP.PassedItems}/{bfclP.ExecutedItems} bestanden";
        }
        else
        {
            KpiBfclValue.Text = "—";
            KpiBfclProgress.Value = 0;
            KpiBfclSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.OneShotRepo, out var oneP))
        {
            var od = rec.OneShotDiagnostics?.WithRecalculatedScores();
            if (od is not null && od.ManualReviewedCount > 0)
            {
                KpiOneShotValue.Text = $"★ {LiveTaskRow.FormatPct(od.HumanPreferredPillarScoreBps)}";
                KpiOneShotProgress.Value = Math.Clamp(od.HumanPreferredPillarScoreBps / 100.0, 0.0, 100.0);
                KpiOneShotSub.Text = $"Auto {(od.PillarScoreBps / 100.0).ToString("0.0", inv)}% · Manuell {od.ManualReviewedCount}/{od.TotalItems} ★ · Clean {od.CleanPassCount}/{od.TotalItems}";
            }
            else
            {
                KpiOneShotValue.Text = LiveTaskRow.FormatPct(oneP.ScoreBps);
                KpiOneShotProgress.Value = Math.Clamp(oneP.ScoreBps / 100.0, 0.0, 100.0);
                KpiOneShotSub.Text = od is not null
                    ? $"Clean {od.CleanPassCount}/{od.TotalItems} · Neg.-Gates {od.NegativeConstraintViolationCount}"
                    : $"{oneP.PassedItems}/{oneP.ExecutedItems} bestanden";
            }
        }
        else
        {
            KpiOneShotValue.Text = "—";
            KpiOneShotProgress.Value = 0;
            KpiOneShotSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.BidiPerturb, out var bidiP))
        {
            KpiBidiValue.Text = LiveTaskRow.FormatPct(bidiP.ScoreBps);
            KpiBidiProgress.Value = Math.Clamp(bidiP.ScoreBps / 100.0, 0.0, 100.0);
            var bd = rec.BidiPerturbDiagnostics;
            KpiBidiSub.Text = bd is not null
                ? $"Fwd {(bd.CanonicalForwardBps / 100.0).ToString("0.0", inv)}% · Flip {(bd.CondFlipSensitivityBps / 100.0).ToString("0.0", inv)}% · FFlip {(bd.CondFalseFlipRateBps / 100.0).ToString("0.0", inv)}%"
                : $"{bidiP.PassedItems}/{bidiP.ExecutedItems} Quartette";
        }
        else
        {
            KpiBidiValue.Text = "—";
            KpiBidiProgress.Value = 0;
            KpiBidiSub.Text = "Nicht enthalten";
        }

        if (rec.PillarScores.TryGetValue(PillarId.AgenticHarness, out var agP))
        {
            var ad = rec.AgenticDiagnostics?.WithRecalculatedScores();
            var effAg = ad is not null && ad.ManualReviewedCount > 0 ? ad.HumanPreferredPillarScoreBps : agP.ScoreBps;
            KpiAgenticValue.Text = ad is not null && ad.ManualReviewedCount > 0
                ? $"{LiveTaskRow.FormatPct(effAg)} ★"
                : LiveTaskRow.FormatPct(effAg);
            KpiAgenticProgress.Value = Math.Clamp(effAg / 100.0, 0.0, 100.0);
            KpiAgenticSub.Text = ad is not null
                ? (ad.ManualReviewedCount > 0
                    ? $"Auto {LiveTaskRow.FormatPct(ad.PillarScoreBps)} · ★ {ad.ManualReviewedCount}/{ad.TotalTasks} · Verif {(ad.SelfVerifiedRateBps / 100.0).ToString("0.0", inv)}%"
                    : $"Comp {ad.CompiledCount}/{ad.TotalTasks} · Verif {(ad.SelfVerifiedRateBps / 100.0).ToString("0.0", inv)}%{(ad.SwarmTaskCount > 0 ? $" · np={ad.SwarmActiveParallelSlots} {ad.SwarmConcurrencyFactor.ToString("0.0", inv)}×" : string.Empty)}")
                : $"{agP.PassedItems}/{agP.ExecutedItems} bestanden";
        }
        else
        {
            KpiAgenticValue.Text = "—";
            KpiAgenticProgress.Value = 0;
            KpiAgenticSub.Text = "Nicht enthalten";
        }

        var ra = rec.ReasoningAnalytics;
        var genText = rec.MeanGenTokPerSec is > 0 ? $"{rec.MeanGenTokPerSec.Value.ToString("0.0", inv)} tok/s" : "— tok/s";
        KpiRuntimeValue.Text = rec.EffectiveReasoningLevel;
        KpiRuntimeShareProgress.Value = Math.Clamp(ra.ThinkingTokenShareBps / 100.0, 0.0, 100.0);
        KpiRuntimeSub.Text = $"{ra.MeanThinkingTokensPerItem.ToString("N0", inv)} Think-Tok/Task · Share {(ra.ThinkingTokenShareBps / 100.0).ToString("0.0", inv)}% · KV {rec.KvCacheKey} · {RuntimeKeys.DisplayBackend(rec.Backend)} · {genText}";

        _liveTaskRows.Clear();
        var seq = 0;
        foreach (var item in rec.Items)
        {
            _liveTaskRows.Add(LiveTaskRow.FromArchivedItem(item, rec.EffectiveReasoningLevel, ++seq));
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
            run.BidiPerturbDiagnostics,
            run.AgenticDiagnostics);

    private void UpdateSubBreakdowns(ArchivedRunRecord rec)
        => UpdateSubBreakdownsCore(
            $"{rec.ModelFamily} ({rec.Quant}) [{rec.EffectiveReasoningLevel}]",
            rec.CodeDiagnostics,
            rec.RulerDiagnostics,
            rec.BfclDiagnostics,
            rec.OneShotDiagnostics,
            rec.BidiPerturbDiagnostics,
            rec.AgenticDiagnostics);

    private void UpdateSubBreakdownsCore(
        string title,
        CodeHybridDiagnosticsSummary? code,
        RulerDiagnosticsSummary? ruler,
        BfclDiagnosticsSummary? bfcl,
        OneShotDiagnosticsSummary? oneshot,
        BidiPerturbDiagnosticsSummary? bidi,
        AgenticDiagnosticsSummary? agentic)
    {
        var inv = CultureInfo.InvariantCulture;
        var pal = ThemeManager.CurrentPalette;
        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        var skyBrush = Frozen(pal.AccentSky);
        var violetBrush = Frozen(pal.AccentViolet);
        var emeraldBrush = Frozen(pal.AccentEmerald);
        var amberBrush = Frozen(pal.AccentAmber);
        var roseBrush = Frozen(pal.AccentRose);
        var cyanBrush = Frozen(pal.AccentCyan);

        SubBreakdownHeaderText.Text = $"Säulen-Detailaufschlüsselung ({title})";

        if (code is not null)
        {
            SubCodeCaptionText.Text = $"Pass@1 {(code.PassAt1Bps / 100.0).ToString("0.0", inv)}% · Pass@2 {(code.PassAt2Bps / 100.0).ToString("0.0", inv)}% · Repariert: {code.SelfRepairedCount}";
            var items = new List<MetricBarItem>();
            foreach (var kv in code.ByLanguageBps.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                items.Add(new MetricBarItem(
                    kv.Key,
                    $"{(kv.Value / 100.0).ToString("0.0", inv)}%",
                    Math.Clamp(kv.Value / 100.0, 0.0, 100.0),
                    skyBrush,
                    $"Programmiersprache {kv.Key}: {(kv.Value / 100.0).ToString("0.00", inv)}% gewichteter Score"));
            }
            foreach (var kv in code.ByTierBps.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                items.Add(new MetricBarItem(
                    $"Stufe {kv.Key}",
                    $"{(kv.Value / 100.0).ToString("0.0", inv)}%",
                    Math.Clamp(kv.Value / 100.0, 0.0, 100.0),
                    emeraldBrush,
                    $"Schwierigkeitsstufe {kv.Key}: {(kv.Value / 100.0).ToString("0.00", inv)}%"));
            }
            SubCodeBarsControl.ItemsSource = items;
        }
        else
        {
            SubCodeCaptionText.Text = "Keine Code-Hybrid-Diagnose vorhanden.";
            SubCodeBarsControl.ItemsSource = Array.Empty<MetricBarItem>();
        }

        if (ruler is not null)
        {
            var execTiers = ruler.Tiers.Where(t => t.ExecutedCount > 0).ToList();
            long FamAvgBps(Func<RulerTierStats, long> sel)
                => execTiers.Count == 0 ? 0L : FixedPointStats.RoundDivToEven(execTiers.Sum(sel), execTiers.Count);

            var qStr = ruler.DepthQuartilesBps is { Length: 4 }
                ? string.Join(" / ", ruler.DepthQuartilesBps.Select(q => $"{(q / 100.0).ToString("0.0", inv)}%"))
                : "—";
            var has768 = ruler.Tiers.Any(t => t.TierTokens == 786_432);
            var has1024 = ruler.Tiers.Any(t => t.TierTokens == 1_048_576);
            var auccLabel = (has768 && has1024) ? "AUCC-8" : has1024 ? "AUCC-7" : "AUCC-6";
            SubRulerCaptionText.Text = $"{auccLabel} {(ruler.FullAucc6Bps / 100.0).ToString("0.0", inv)}% · Q1–Q4 [{qStr}] · {ruler.TokenCalibrationMode}";

            var fams = new (string Label, long Bps, string Tip)[]
            {
                ("MK-NIAH", FamAvgBps(t => t.MkNiahBps), "Multi-Key Needle-in-a-Haystack über alle getesteten Kontextstufen"),
                ("MV-HOP", FamAvgBps(t => t.MvHopBps), "Multi-Variable Referential Hopping über lange Kontexte"),
                ("FREQ-AGG", FamAvgBps(t => t.FreqAggBps), "Häufigkeits-/Aggregations-Zählung über den gesamten Prompt"),
                ("QA-SYNTH", FamAvgBps(t => t.QaSynthBps), "Verteilte Multi-Fakt-Synthese")
            };
            SubRulerBarsControl.ItemsSource = fams.Select(f => new MetricBarItem(
                f.Label,
                execTiers.Count > 0 ? $"{(f.Bps / 100.0).ToString("0.0", inv)}%" : "—",
                execTiers.Count > 0 ? Math.Clamp(f.Bps / 100.0, 0.0, 100.0) : 0.0,
                violetBrush,
                f.Tip)).ToList();
        }
        else
        {
            SubRulerCaptionText.Text = "Keine RULER-Diagnose vorhanden.";
            SubRulerBarsControl.ItemsSource = Array.Empty<MetricBarItem>();
        }

        if (bfcl is not null)
        {
            SubBfclCaptionText.Text = $"Native: {bfcl.NativeToolCallItems} · Fallback: {bfcl.TextFallbackToolCallItems} · Abst.: {bfcl.AbstentionPassCount}/{bfcl.AbstentionTotalCount} · Verst.: {bfcl.CriticalInvariantViolations}";
            SubBfclBarsControl.ItemsSource = bfcl.ByCategoryBps
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new MetricBarItem(
                    kv.Key,
                    $"{(kv.Value / 100.0).ToString("0.0", inv)}%",
                    Math.Clamp(kv.Value / 100.0, 0.0, 100.0),
                    emeraldBrush,
                    $"BFCL Kategorie {kv.Key}: {(kv.Value / 100.0).ToString("0.00", inv)}%"))
                .ToList();
        }
        else
        {
            SubBfclCaptionText.Text = "Keine BFCL-Diagnose vorhanden.";
            SubBfclBarsControl.ItemsSource = Array.Empty<MetricBarItem>();
        }

        if (oneshot is not null)
        {
            var od = oneshot.WithRecalculatedScores();
            SubOneShotCaptionText.Text = od.ManualReviewedCount > 0
                ? $"★ HumanPref {(od.HumanPreferredPillarScoreBps / 100.0).ToString("0.0", inv)}% · Auto {(od.PillarScoreBps / 100.0).ToString("0.0", inv)}% · Reviews: {od.ManualReviewedCount}/{od.TotalItems}"
                : $"Compiled: {od.CompiledCount}/{od.TotalItems} · Clean: {od.CleanPassCount}/{od.TotalItems} · Neg.-Gates: {od.NegativeConstraintViolationCount}";

            var items = new List<MetricBarItem>();
            foreach (var kv in od.TaskScoresBps.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var hasManual = od.ManualReviews.TryGetValue(kv.Key, out var rev);
                var showBps = hasManual ? rev!.OverallScoreBps : kv.Value;
                var label = hasManual ? $"{kv.Key} ★" : kv.Key;
                var tip = hasManual
                    ? $"{kv.Key}: Manuell ★ {(rev!.OverallScoreBps / 100.0).ToString("0.0", inv)}% vs Auto {(kv.Value / 100.0).ToString("0.0", inv)}%"
                    : $"{kv.Key}: Auto-Gate {(kv.Value / 100.0).ToString("0.0", inv)}% (noch unbewertet)";
                items.Add(new MetricBarItem(
                    label,
                    $"{(showBps / 100.0).ToString("0.0", inv)}%",
                    Math.Clamp(showBps / 100.0, 0.0, 100.0),
                    hasManual ? emeraldBrush : amberBrush,
                    tip));
            }
            SubOneShotBarsControl.ItemsSource = items;
        }
        else
        {
            SubOneShotCaptionText.Text = "Keine One-Shot-Diagnose vorhanden.";
            SubOneShotBarsControl.ItemsSource = Array.Empty<MetricBarItem>();
        }

        if (bidi is not null)
        {
            SubBidiCaptionText.Text = $"Canon.Fwd {(bidi.CanonicalForwardBps / 100.0).ToString("0.0", inv)}% · Full {bidi.FullPassCount}/{bidi.TotalQuartets} · FFlip {(bidi.CondFalseFlipRateBps / 100.0).ToString("0.0", inv)}%";
            var metrics = new List<MetricBarItem>
            {
                new("Cond. True-Flip", $"{(bidi.CondFlipSensitivityBps / 100.0).ToString("0.0", inv)}%", Math.Clamp(bidi.CondFlipSensitivityBps / 100.0, 0.0, 100.0), roseBrush, "P(CF korrekt | FWD korrekt): kausale Sensitivität"),
                new("Cond. Bidi (INV)", $"{(bidi.CondBidirectionalBps / 100.0).ToString("0.0", inv)}%", Math.Clamp(bidi.CondBidirectionalBps / 100.0, 0.0, 100.0), roseBrush, "P(INV korrekt | FWD korrekt): Rückwärts-Abduktion"),
                new("Cond. Invariance", $"{(bidi.CondInvarianceBps / 100.0).ToString("0.0", inv)}%", Math.Clamp(bidi.CondInvarianceBps / 100.0, 0.0, 100.0), emeraldBrush, "P(ISO korrekt | FWD korrekt): Stabilität unter Rauschen")
            };
            foreach (var kv in bidi.ByDomainBps.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                metrics.Add(new MetricBarItem(
                    kv.Key,
                    $"{(kv.Value / 100.0).ToString("0.0", inv)}%",
                    Math.Clamp(kv.Value / 100.0, 0.0, 100.0),
                    skyBrush,
                    $"Domäne {kv.Key}: {(kv.Value / 100.0).ToString("0.00", inv)}%"));
            }
            SubBidiBarsControl.ItemsSource = metrics;
        }
        else
        {
            SubBidiCaptionText.Text = "Keine Bidirectional/Perturbation-Diagnose vorhanden.";
            SubBidiBarsControl.ItemsSource = Array.Empty<MetricBarItem>();
        }

        if (agentic is not null)
        {
            var swarmBit = agentic.SwarmTaskCount > 0
                ? $" · Swarm np={agentic.SwarmActiveParallelSlots} ({agentic.SwarmMaxWorkersSpawned}w, {agentic.SwarmConcurrencyFactor.ToString("0.00", inv)}×)"
                : string.Empty;
            SubAgenticCaptionText.Text = $"Comp {agentic.CompiledCount}/{agentic.TotalTasks} · Verif {(agentic.SelfVerifiedRateBps / 100.0).ToString("0.0", inv)}% · {agentic.TotalTurnsUsed} Turns / {agentic.TotalToolCalls} Tools{swarmBit}";

            var agItems = new List<MetricBarItem>();
            foreach (var t in agentic.Tasks)
            {
                var flags = $"{(t.Compiled ? "✓ Build" : "✗ Build")} · {(t.SelfVerified ? "✓ Verif" : "⚠ Unverif")} · {t.TurnsUsed} Turns";
                agItems.Add(new MetricBarItem(
                    $"{t.TaskId} ({t.Language})",
                    $"{(t.ScoreBps / 100.0).ToString("0.0", inv)}%",
                    Math.Clamp(t.ScoreBps / 100.0, 0.0, 100.0),
                    t.Passed ? emeraldBrush : cyanBrush,
                    $"{t.Title} ({t.Tier}): {(t.ScoreBps / 100.0).ToString("0.00", inv)}% · {flags}"));
            }
            SubAgenticBarsControl.ItemsSource = agItems;
        }
        else
        {
            SubAgenticCaptionText.Text = "Keine Agentic-Harness-Diagnose vorhanden.";
            SubAgenticBarsControl.ItemsSource = Array.Empty<MetricBarItem>();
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
        if (FindVisualAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is null)
        {
            return;
        }

        if (LiveTasksDataGrid.SelectedItem is not LiveTaskRow row)
        {
            return;
        }

        if (string.Equals(row.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
        {
            if (OneShotRunComboBox.ItemsSource is List<ArchivedRunChoice> studioRuns)
            {
                var rIdx = !string.IsNullOrWhiteSpace(_activeOverviewRecordId)
                    ? studioRuns.FindIndex(r => string.Equals(r.RecordId, _activeOverviewRecordId, StringComparison.OrdinalIgnoreCase))
                    : -1;
                if (rIdx < 0)
                {
                    rIdx = studioRuns.FindIndex(r => r.Record.Items.Any(i =>
                        string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(i.ItemId, row.ItemId, StringComparison.OrdinalIgnoreCase)));
                }
                if (rIdx >= 0 && OneShotRunComboBox.SelectedIndex != rIdx)
                {
                    OneShotRunComboBox.SelectedIndex = rIdx;
                }
            }

            if (OneShotTasksListBox.ItemsSource is IEnumerable<OneShotStudioTaskItem> studioItems)
            {
                var target = studioItems.FirstOrDefault(x => string.Equals(x.TaskId, row.ItemId, StringComparison.OrdinalIgnoreCase));
                if (target is not null)
                {
                    OneShotTasksListBox.SelectedItem = target;
                }
            }
            MainTabControl.SelectedItem = OneShotStudioTabItem;
            return;
        }

        if (RawRunComboBox.ItemsSource is List<ArchivedRunChoice> rawRuns)
        {
            var rIdx = !string.IsNullOrWhiteSpace(_activeOverviewRecordId)
                ? rawRuns.FindIndex(r => string.Equals(r.RecordId, _activeOverviewRecordId, StringComparison.OrdinalIgnoreCase))
                : -1;
            if (rIdx < 0)
            {
                rIdx = rawRuns.FindIndex(r => r.Record.Items.Any(i =>
                    string.Equals(i.PillarId, row.PillarId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(i.ItemId, row.ItemId, StringComparison.OrdinalIgnoreCase)));
            }
            if (rIdx >= 0 && RawRunComboBox.SelectedIndex != rIdx)
            {
                RawRunComboBox.SelectedIndex = rIdx;
            }
        }

        SelectRawItemByIds(row.PillarId, row.ItemId);
        MainTabControl.SelectedItem = RawOutputsTabItem;
    }

    // ==================== TAB 2: ONE-SHOT STUDIO & MANUELLE BEWERTUNG ====================

    private async Task MaterializeArchiveOneShotsInBackgroundAsync()
    {
        try
        {
            if (string.Equals(Environment.GetEnvironmentVariable("PANDABENCH_SKIP_AUTO_MATERIALIZE"), "1", StringComparison.Ordinal))
            {
                return;
            }

            var suite = GetOrLoadSuite();
            if (suite is null || _archiveRecords.Count == 0)
            {
                return;
            }

            var snapshot = _archiveRecords.ToList();
            var toolchain = _toolchain
                ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: _shutdownCts.Token);

            var (_, anyChanged) = await Task.Run(() =>
                OneShotArtifactStore.MaterializeMissingArtifactsForArchiveAsync(
                    snapshot,
                    suite,
                    _paths,
                    toolchain,
                    msg => Dispatcher.BeginInvoke(() => RunStatusTextBlock.Text = msg),
                    _shutdownCts.Token), _shutdownCts.Token);

            if (anyChanged && !_shutdownCts.IsCancellationRequested)
            {
                _loadedDiskRunsByRecordId.Clear();
                await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false);
                RunStatusTextBlock.Text = $"One-Shot Artefakte & Vorschau-Screenshots bereit ({_archiveRecords.Count} Läufe).";
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown during background materialization.
        }
        catch
        {
            // Best effort background materialization only.
        }
    }

    private LoadedSuite? GetOrLoadSuite()
    {
        if (_cachedSuite is not null)
        {
            return _cachedSuite;
        }

        try
        {
            var validation = SuiteManifestLoader.LoadAndValidate(_paths.AssetRoot);
            _cachedSuite = validation.LoadedSuite;
            return _cachedSuite;
        }
        catch
        {
            return null;
        }
    }

    private void RefreshOneShotStudioRunSelectors(string? preferRecordId = null, bool preserveUnsavedManualInputs = false)
    {
        var inv = CultureInfo.InvariantCulture;
        if (OneShotPillarFilterComboBox.ItemsSource is null)
        {
            _isInitializing = true;
            try
            {
                OneShotPillarFilterComboBox.ItemsSource = new List<ComboOption<string>>
                {
                    new("all", "Alle (OS + AG: 10)"),
                    new("oneshot", "One-Shot (OS-01..06)"),
                    new("agentic", "Agentic & Swarm (AG-01..04)")
                };
                OneShotPillarFilterComboBox.SelectedIndex = 0;
            }
            finally
            {
                _isInitializing = false;
            }
        }

        var ordered = _archiveRecords
            .OrderByDescending(r => r.OneShotDiagnostics is not null
                                    || r.AgenticDiagnostics is not null
                                    || r.PillarScores.ContainsKey(PillarId.OneShotRepo)
                                    || r.PillarScores.ContainsKey(PillarId.AgenticHarness))
            .ThenByDescending(r => r.CompletedAt)
            .ToList();

        var runChoices = ordered.Select(r =>
        {
            var od = r.OneShotDiagnostics?.WithRecalculatedScores();
            var ad = r.AgenticDiagnostics?.WithRecalculatedScores();
            var osBps = od?.PillarScoreBps ?? (r.PillarScores.TryGetValue(PillarId.OneShotRepo, out var ps) ? ps.ScoreBps : 0L);
            var hasAg = ad is not null || r.PillarScores.ContainsKey(PillarId.AgenticHarness);
            var agBps = ad?.PillarScoreBps ?? (r.PillarScores.TryGetValue(PillarId.AgenticHarness, out var aps) ? aps.ScoreBps : 0L);
            var revCount = (od?.ManualReviewedCount ?? 0) + (ad?.ManualReviewedCount ?? 0);
            var total = (od?.TotalItems ?? 0) + (ad?.TotalTasks ?? 0);
            var parts = new List<string>();
            if (od is not null || r.PillarScores.ContainsKey(PillarId.OneShotRepo))
                parts.Add($"OS {(osBps / 100.0).ToString("0.0", inv)}%");
            if (hasAg)
                parts.Add($"AG {(agBps / 100.0).ToString("0.0", inv)}%");
            if (revCount > 0)
                parts.Add($"★{revCount}/{Math.Max(revCount, total)}");
            var tag = parts.Count > 0 ? string.Join(" · ", parts) : "ohne Studio-Tasks";
            return new ArchivedRunChoice(
                r.RecordId,
                $"{r.ModelFamily} ({r.Quant}) · [{r.EffectiveReasoningLevel}] · {RuntimeKeys.DisplayBackend(r.Backend)} · {tag} · {r.CompletedAt.LocalDateTime:MM-dd HH:mm}",
                $"{r.ModelFamily} ({r.Quant}) [{r.EffectiveReasoningLevel}]",
                r,
                _inMemoryRunsByRecordId.GetValueOrDefault(r.RecordId));
        }).ToList();

        var compareChoices = new List<ComboOption<string?>>
        {
            new(null, "Kein Vergleichslauf")
        };
        foreach (var rc in runChoices)
        {
            compareChoices.Add(new ComboOption<string?>(rc.RecordId, rc.Label));
        }

        _isInitializing = true;
        try
        {
            var prevA = preferRecordId ?? (OneShotRunComboBox.SelectedItem as ArchivedRunChoice)?.RecordId;
            var prevB = GetSelectedComboValue<string?>(OneShotCompareRunComboBox, null);

            OneShotRunComboBox.ItemsSource = runChoices;
            if (runChoices.Count > 0)
            {
                var idxA = !string.IsNullOrWhiteSpace(prevA)
                    ? runChoices.FindIndex(c => string.Equals(c.RecordId, prevA, StringComparison.OrdinalIgnoreCase))
                    : -1;
                OneShotRunComboBox.SelectedIndex = idxA >= 0 ? idxA : 0;
            }
            else
            {
                OneShotRunComboBox.SelectedIndex = -1;
            }

            OneShotCompareRunComboBox.ItemsSource = compareChoices;
            if (!string.IsNullOrWhiteSpace(prevB) && compareChoices.Any(c => string.Equals(c.Value, prevB, StringComparison.OrdinalIgnoreCase)))
            {
                SelectComboOption(OneShotCompareRunComboBox, prevB);
            }
            else
            {
                OneShotCompareRunComboBox.SelectedIndex = 0;
            }
        }
        finally
        {
            _isInitializing = false;
        }

        RefreshOneShotTasksForSelectedRun(preferTaskId: null, preserveUnsavedManualInputs: preserveUnsavedManualInputs);
    }

    private void OneShotRunComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            RefreshOneShotTasksForSelectedRun();
        }
    }

    private void OneShotCompareRunComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            DisplaySelectedOneShotTask();
        }
    }

    private void OneShotPillarFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            RefreshOneShotTasksForSelectedRun();
        }
    }

    private string? TryReadOneShotErrorDetail(ArchivedRunRecord rec, string taskId, string? taskFolder, ArchivedItemScore? archivedItem)
    {
        if (!_inMemoryRunsByRecordId.TryGetValue(rec.RecordId, out var fullRun))
        {
            _loadedDiskRunsByRecordId.TryGetValue(rec.RecordId, out fullRun);
        }

        var fullItem = fullRun?.AllItemsSorted.FirstOrDefault(i =>
            string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase)
            && string.Equals(i.ItemId, taskId, StringComparison.OrdinalIgnoreCase));
        if (fullItem is not null
            && !string.IsNullOrWhiteSpace(fullItem.VerificationLog)
            && (string.Equals(fullItem.Status, "Error", StringComparison.OrdinalIgnoreCase) || !fullItem.Compiled))
        {
            return LiveTaskRow.CollapseOneLine(fullItem.VerificationLog, 220);
        }

        if (!string.IsNullOrWhiteSpace(taskFolder))
        {
            var errPath = Path.Combine(taskFolder, "error.txt");
            if (File.Exists(errPath))
            {
                try
                {
                    var raw = File.ReadAllText(errPath, Encoding.UTF8);
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        return LiveTaskRow.CollapseOneLine(raw, 220);
                    }
                }
                catch
                {
                    // Best-effort read only.
                }
            }
        }

        if (archivedItem?.TruncatedInThinking == true)
        {
            return "Antwort im Thinking-Block abgeschnitten (Truncated-in-Thinking).";
        }

        if (archivedItem?.ThinkingLoopDetected == true)
        {
            return "Thinking-Loop erkannt.";
        }

        return null;
    }

    private void RefreshOneShotTasksForSelectedRun(string? preferTaskId = null, bool preserveUnsavedManualInputs = false)
    {
        var inv = CultureInfo.InvariantCulture;
        var selectedTaskId = preferTaskId ?? (OneShotTasksListBox.SelectedItem as OneShotStudioTaskItem)?.TaskId;
        var earlyExit = false;

        _isRefreshingOneShotTasks = true;
        try
        {
            _oneShotTaskItems.Clear();

            if (OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice)
            {
                OneShotSummaryAutoPill.Text = "Auto-Gate Ø: —";
                OneShotSummaryManualPill.Text = "Manuell ★ Ø: — (0/6)";
                OneShotSummaryEffectivePill.Text = "Human-Preferred: —";
                OneShotSummaryPlayablePill.Text = "Spielbar: 0/6";
                earlyExit = true;
                return;
            }

            var rec = choice.Record;
            var suite = GetOrLoadSuite();
            if (suite is null)
            {
                earlyExit = true;
                return;
            }

            var runDir = OneShotArtifactStore.ResolveRunDirectory(rec, _paths);
            var filterMode = GetSelectedComboValue(OneShotPillarFilterComboBox, "all");
            var includeOs = filterMode is "all" or "oneshot";
            var includeAg = filterMode is "all" or "agentic";

            var diskReviews = OneShotArtifactStore.LoadManualReviews(runDir);
            var diag = rec.OneShotDiagnostics;
            var mergedReviews = new Dictionary<string, OneShotManualReview>(
                diag?.ManualReviews ?? new Dictionary<string, OneShotManualReview>(),
                StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in diskReviews)
            {
                mergedReviews[k] = v;
            }

            var agDiskReviews = OneShotArtifactStore.LoadAgenticManualReviews(runDir);
            var agDiag = rec.AgenticDiagnostics;
            var mergedAgReviews = new Dictionary<string, OneShotManualReview>(
                agDiag?.ManualReviews ?? new Dictionary<string, OneShotManualReview>(),
                StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in agDiskReviews)
            {
                mergedAgReviews[k] = v;
            }

            var itemScores = new Dictionary<string, ArchivedItemScore>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in rec.Items.Where(i => string.Equals(i.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase)))
            {
                itemScores[it.ItemId] = it;
            }

            var agItemScores = new Dictionary<string, ArchivedItemScore>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in rec.Items.Where(i => string.Equals(i.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase)))
            {
                agItemScores[it.ItemId] = it;
            }

            var playableCount = 0;
            var visibleCatalogCount = 0;
            if (includeOs)
            {
                visibleCatalogCount += suite.OneShotRepo.Tasks.Count;
                foreach (var task in suite.OneShotRepo.Tasks)
                {
                    var isQueried = itemScores.TryGetValue(task.Id, out var archivedItem)
                                    || (diag?.TaskScoresBps.ContainsKey(task.Id) ?? false);
                    var autoBps = archivedItem?.ScoreBps
                                  ?? (diag is not null && diag.TaskScoresBps.TryGetValue(task.Id, out var ts) ? ts : 0L);

                    OneShotArtifactRecord? indexedArt = null;
                    diag?.Artifacts.TryGetValue(task.Id, out indexedArt);

                    var taskFolder = !string.IsNullOrWhiteSpace(runDir)
                        ? OneShotArtifactStore.GetTaskFolderPath(runDir, task.Id, task.Slug)
                        : string.Empty;
                    var diskArt = !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(taskFolder) && Directory.Exists(taskFolder)
                        ? OneShotArtifactStore.BuildArtifactRecord(task, runDir, taskFolder, indexedArt?.RubricBreakdown)
                        : indexedArt;

                    var isCpp = string.Equals(task.ArtifactType, "cpp20_win32", StringComparison.OrdinalIgnoreCase);
                    var entryPath = diskArt is not null && !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(diskArt.RelativeEntryPath)
                        ? Path.GetFullPath(Path.Combine(runDir, diskArt.RelativeEntryPath.Replace('/', Path.DirectorySeparatorChar)))
                        : string.Empty;
                    var sourcePath = diskArt is not null && !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(diskArt.RelativeSourcePath)
                        ? Path.GetFullPath(Path.Combine(runDir, diskArt.RelativeSourcePath.Replace('/', Path.DirectorySeparatorChar)))
                        : string.Empty;
                    var previewPath = diskArt is not null && !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(diskArt.RelativePreviewImagePath)
                        ? Path.GetFullPath(Path.Combine(runDir, diskArt.RelativePreviewImagePath.Replace('/', Path.DirectorySeparatorChar)))
                        : string.Empty;

                    var isPlayable = diskArt?.IsPlayable == true || (!isCpp && !string.IsNullOrWhiteSpace(entryPath) && File.Exists(entryPath));
                    var hasSource = !string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath);
                    if (isPlayable)
                    {
                        playableCount++;
                    }

                    var isErrorStatus = string.Equals(archivedItem?.Status, "Error", StringComparison.OrdinalIgnoreCase);
                    var errorDetail = TryReadOneShotErrorDetail(rec, task.Id, taskFolder, archivedItem);
                    var hasReview = mergedReviews.TryGetValue(task.Id, out var review);
                    var previewImg = LoadBitmapNonLocking(previewPath);
                    var statusCat = !isQueried
                        ? "skipped"
                        : (autoBps >= 8_500 ? "passed" : (autoBps > 0 ? "partial" : "failed"));

                    var rubricRows = (diskArt?.RubricBreakdown ?? Array.Empty<OneShotCheckResult>())
                        .Select(chk => new OneShotRubricRow(
                            chk.Passed ? "PASS" : "FAIL",
                            chk.Passed,
                            chk.Name,
                            $"Gew. {chk.Weight}%",
                            $"{(chk.ScoreBps / 100.0).ToString("0.0", inv)}%",
                            chk.Detail))
                        .ToList();

                    var summaryText = task.Id.ToUpperInvariant() switch
                    {
                        "OS-01" => "Stylische Web-App (Glassmorphism/CSS-Grid/SVG + interaktives Adoptions-Modal).",
                        "OS-02" => "Echte 7-Stationen-Physiksimulation auf HTML5 Canvas (ohne Timer-Fakes).",
                        "OS-03" => "12-Folien Keynote-Deck mit [R-03], 48.0 Mio EUR & SVG-Charts (Arrow/Home/End).",
                        "OS-04" => "Arcade Asteroids Canvas-Shooter mit 4 Waffen, Partikeln & WebAudio-Synth.",
                        "OS-05" => "Design-offenes Single-File Offline Browser OS (Multi-Window-Manager, VFS, Explorer, Terminal, Editor, Settings & 2 selbstgewählte Spezial-Features).",
                        "OS-06" => "Multi-File prozedurales Pixel-Art RPG (Canvas + Pixel/Audio/AI ES-Module).",
                        _ => task.Title
                    };

                    var controlsHint = task.Id.ToUpperInvariant() switch
                    {
                        "OS-01" => "Browser: Kätzchen holen / Adopt-Buttons testen, Fortschritts-Modal & Layout prüfen.",
                        "OS-02" => "Canvas: Simulation starten (Start/Reset) und prüfen, ob Kollisionen physikalisch ausgelöst werden.",
                        "OS-03" => "Navigation: Pfeiltasten / Leertaste / Home / End oder Klick durch alle 12 Slides.",
                        "OS-04" => "Steuerung: WASD / Pfeile = Flug · Leertaste = Schuss · 1–4 = Waffenwechsel.",
                        "OS-05" => "Browser-OS: Apps starten · Fenster ziehen/skalieren/minimieren · Terminal (help, ls, cat), VFS & die 2 Spezial-Features testen.",
                        "OS-06" => "Lokal-HTTP-Server (1-Klick): WASD / Pfeile = Bewegen · Space / Klick = Angriff · Dialoge/Gegner.",
                        _ => string.Empty
                    };

                    var typeBadge = task.ArtifactType.ToLowerInvariant() switch
                    {
                        "cpp20_win32" => "C++20 Win32",
                        "multifile_html" => "HTML Multi-File",
                        _ => "HTML Single-File"
                    };

                    var glyph = task.Id.ToUpperInvariant() switch
                    {
                        "OS-01" => "🐱",
                        "OS-02" => "⚙",
                        "OS-03" => "📊",
                        "OS-04" => "🚀",
                        "OS-05" => "🖥️",
                        "OS-06" => "🐼",
                        _ => "◈"
                    };

                    var placeholder = isPlayable
                        ? "Kein Vorschaubild vorhanden — klicken Sie '▶ Live im Browser testen (Lokal-Server)'."
                        : (isQueried
                            ? (!string.IsNullOrWhiteSpace(errorDetail)
                                ? $"Kein spielbares Web-Artefakt gespeichert ({errorDetail}). Mit '↻ Diesen Test neu abfragen' wiederholbar oder Details unter '</> Code & Prompt' prüfen."
                                : "Dieser Task wurde ausgeführt, hat aber kein spielbares Artefakt erzeugt (z. B. Fehler oder Timeout). Mit '↻ Diesen Test neu abfragen' wiederholbar oder Details unter '</> Code & Prompt' prüfen.")
                            : "Dieser Original-Test wurde in diesem Lauf noch nicht ausgeführt. Mit '⚡ Fehlende nachholen' ergänzbar.");

                    var combinedText = hasReview
                        ? $"★ Note: {(review!.OverallScoreBps / 100.0).ToString("0.0", inv)}% ({review.VisualDesignScore10}/{review.FunctionalityScore10}/{review.CreativityScore10}/{review.PromptFidelityScore10})"
                        : (isQueried ? "☆ Noch unbewertet" : "⏳ Nicht abgefragt");
                    var requeryCount = archivedItem?.RequeryCount ?? 0;
                    var requeryNote = archivedItem?.RequeryNote;
                    if (requeryCount > 0)
                    {
                        combinedText = $"{combinedText} · ↻{requeryCount}";
                    }

                    var fileStats = isPlayable && diskArt is not null && diskArt.FileCount > 0
                        ? $"{diskArt.FileCount} Datei(en) · {(diskArt.TotalBytes / 1024.0).ToString("0.0", inv)} KB · Startbereit"
                        : (hasSource && diskArt is not null && diskArt.FileCount > 0
                            ? $"{diskArt.FileCount} Datei(en) · {(diskArt.TotalBytes / 1024.0).ToString("0.0", inv)} KB · Nur Quelltext"
                            : (isQueried
                                ? (isErrorStatus ? "Fehler — kein spielbares Artefakt erzeugt" : "Kein spielbares Artefakt erzeugt")
                                : "Noch keine Dateien erzeugt"));
                    if (requeryCount > 0 && !string.IsNullOrWhiteSpace(requeryNote))
                    {
                        fileStats = $"{fileStats} · {requeryNote}";
                    }

                    _oneShotTaskItems.Add(new OneShotStudioTaskItem
                    {
                        PillarId = PillarId.OneShotRepo,
                        TaskId = task.Id,
                        Slug = task.Slug,
                        Title = task.Title,
                        Summary = summaryText,
                        ControlsHint = controlsHint,
                        ArtifactType = task.ArtifactType,
                        ArtifactTypeBadge = typeBadge,
                        IsQueried = isQueried,
                        IsPlayable = isPlayable || (isCpp && hasSource),
                        IsCpp = isCpp,
                        HasSource = hasSource,
                        AutoScoreBps = autoBps,
                        AutoScoreDisplay = !isQueried ? "Fehlt" : (isErrorStatus ? "Error" : $"Auto {(autoBps / 100.0).ToString("0.0", inv)}%"),
                        HasManualReview = hasReview,
                        ManualScoreBps = review?.OverallScoreBps ?? 0L,
                        ManualScoreDisplay = hasReview ? $"★ {(review!.OverallScoreBps / 100.0).ToString("0.0", inv)}%" : "Unbewertet",
                        CombinedBadgeText = combinedText,
                        StatusCategory = statusCat,
                        PreviewImage = previewImg,
                        PlaceholderGlyph = glyph,
                        PlaceholderText = placeholder,
                        TaskFolderPath = taskFolder,
                        EntryFilePath = entryPath,
                        SourceFilePath = sourcePath,
                        WebInspectorFilePath = isCpp ? string.Empty : entryPath,
                        FileStatsDisplay = fileStats,
                        PlayButtonText = isCpp ? "▶ EXE" : "▶ Browser",
                        RubricRows = rubricRows,
                        ExistingReview = review,
                        ErrorDetail = errorDetail,
                        RequeryCount = requeryCount,
                        RequeryNote = requeryNote
                    });
                }
            }

            if (includeAg)
            {
                visibleCatalogCount += suite.AgenticHarness.Tasks.Count;
                foreach (var agTask in suite.AgenticHarness.Tasks)
                {
                    var isQueried = agItemScores.TryGetValue(agTask.Id, out var archivedItem)
                                    || (agDiag?.TaskScoresBps.ContainsKey(agTask.Id) ?? false);
                    var agDetail = agDiag?.Tasks.FirstOrDefault(t => string.Equals(t.TaskId, agTask.Id, StringComparison.OrdinalIgnoreCase));
                    var autoBps = archivedItem?.ScoreBps
                                  ?? (agDiag is not null && agDiag.TaskScoresBps.TryGetValue(agTask.Id, out var ts) ? ts : agDetail?.ScoreBps ?? 0L);

                    AgenticArtifactRecord? indexedArt = null;
                    agDiag?.Artifacts.TryGetValue(agTask.Id, out indexedArt);

                    var taskFolder = !string.IsNullOrWhiteSpace(runDir)
                        ? OneShotArtifactStore.GetAgenticTaskFolderPath(runDir, agTask.Id, agTask.Slug)
                        : string.Empty;
                    var diskArt = !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(taskFolder) && Directory.Exists(taskFolder)
                        ? AgenticHarnessEvaluator.BuildArtifactRecord(agTask, runDir, taskFolder, indexedArt?.RubricBreakdown)
                        : indexedArt;

                    var isCpp = string.Equals(agTask.Language, "cpp20", StringComparison.OrdinalIgnoreCase);
                    var entryPath = diskArt is not null && !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(diskArt.RelativeEntryPath)
                        ? Path.GetFullPath(Path.Combine(runDir, diskArt.RelativeEntryPath.Replace('/', Path.DirectorySeparatorChar)))
                        : string.Empty;
                    var webPath = diskArt is not null && !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(diskArt.RelativeWebInspectorPath)
                        ? Path.GetFullPath(Path.Combine(runDir, diskArt.RelativeWebInspectorPath.Replace('/', Path.DirectorySeparatorChar)))
                        : string.Empty;
                    var sourcePath = diskArt is not null && !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(diskArt.RelativeSourcePath)
                        ? Path.GetFullPath(Path.Combine(runDir, diskArt.RelativeSourcePath.Replace('/', Path.DirectorySeparatorChar)))
                        : string.Empty;
                    var previewPath = diskArt is not null && !string.IsNullOrWhiteSpace(runDir) && !string.IsNullOrWhiteSpace(diskArt.RelativePreviewImagePath)
                        ? Path.GetFullPath(Path.Combine(runDir, diskArt.RelativePreviewImagePath.Replace('/', Path.DirectorySeparatorChar)))
                        : string.Empty;

                    var hasExe = isCpp && !string.IsNullOrWhiteSpace(entryPath) && entryPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(entryPath);
                    var hasWeb = !string.IsNullOrWhiteSpace(webPath) && File.Exists(webPath);
                    var hasSource = !string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath);
                    var isPlayable = hasExe || hasWeb;
                    if (isPlayable) playableCount++;

                    var isErrorStatus = string.Equals(archivedItem?.Status, "Error", StringComparison.OrdinalIgnoreCase);
                    var hasReview = mergedAgReviews.TryGetValue(agTask.Id, out var review);
                    var previewImg = LoadBitmapNonLocking(previewPath);
                    var statusCat = !isQueried
                        ? "skipped"
                        : (autoBps >= 8_500 ? "passed" : (autoBps > 0 ? "partial" : "failed"));

                    var rubricRows = (diskArt?.RubricBreakdown ?? Array.Empty<OneShotCheckResult>())
                        .Select(chk => new OneShotRubricRow(
                            chk.Passed ? "PASS" : "FAIL",
                            chk.Passed,
                            chk.Name,
                            $"Gew. {chk.Weight}%",
                            $"{(chk.ScoreBps / 100.0).ToString("0.0", inv)}%",
                            chk.Detail))
                        .ToList();

                    var summaryText = agTask.Id.ToUpperInvariant() switch
                    {
                        "AG-01" => "Pi-Harness C++20 3D Splatter Skateboarding Engine (Win32/OpenGL/WinMM, 0 Fremdlibs, --smoke-test & spielbare EXE).",
                        "AG-02" => "Formell verifiziertes Escrow-Ledger in Lean 4.36 (4 Theoreme, 0 sorryAx) + interaktiver Ledger-Playground.",
                        "AG-03" => "Echtes WebAssembly-Binärmodul rein in 0/1-Bits (ohne Compiler/Skripte) + Live V8-Runner & Linear-Memory-Inspektor.",
                        "AG-04" => "4-Worker Parallel-Swarm (np=4) F# 10 MiniFlux Compiler & Gas-VM + Swarm-Swimlane & 6-Modul Code-Explorer.",
                        _ => agTask.Title
                    };

                    var controlsHint = agTask.Id.ToUpperInvariant() switch
                    {
                        "AG-01" => "Natives 3D-Game (EXE): WASD/Pfeile · Space = Ollie · B = Ragdoll-Bail · R = Respawn · H = HUD (plus Browser-Workbench für Replay & Code).",
                        "AG-02" => "Browser-Workbench: Deposit/Lock/Release/Freeze/Batch-Rollback live im Ledger-Playground testen & Lean-Beweise prüfen.",
                        "AG-03" => "Browser-Workbench: Das echte 0/1-Bit .wasm des Modells live im Browser-V8 ausführen (mix32, collatz_steps, xor_checksum + 64-Byte Memory-Grid).",
                        "AG-04" => "Browser-Workbench: 4-Worker Swarm-Parallelität (np=4, Speedup), MiniFlux-Beispiele & alle 6 F#-Module inspizieren.",
                        _ => string.Empty
                    };

                    var typeBadge = agTask.Id.ToUpperInvariant() switch
                    {
                        "AG-01" => "Agentic C++20",
                        "AG-02" => "Agentic Lean 4",
                        "AG-03" => "Agentic 0/1 Wasm",
                        "AG-04" => "Swarm F# (np=4)",
                        _ => $"Agentic {agTask.Language}"
                    };

                    var glyph = agTask.Id.ToUpperInvariant() switch
                    {
                        "AG-01" => "🛹",
                        "AG-02" => "⚖️",
                        "AG-03" => "🧬",
                        "AG-04" => "🐝",
                        _ => "🤖"
                    };

                    var placeholder = isPlayable
                        ? (hasExe
                            ? "Natives C++20 Skate-Game (skategame.exe) + interaktive Browser-Workbench bereit."
                            : "Interaktive Browser-Workbench bereit — klicken Sie '▶ Live-Workbench im Browser testen'.")
                        : (isQueried
                            ? "Agentic-Task abgeschlossen, aber noch keine Workbench/EXE gespeichert (Details unter '</> Code & Prompt')."
                            : "Agentic-Task in diesem Lauf noch nicht ausgeführt. Mit '⚡ Fehlende nachholen' ergänzbar.");

                    var turnsTag = agDetail is not null ? $" · {agDetail.TurnsUsed}T/{agDetail.ToolCallsExecuted}Tools" : string.Empty;
                    var combinedText = hasReview
                        ? $"★ Note: {(review!.OverallScoreBps / 100.0).ToString("0.0", inv)}% ({review.VisualDesignScore10}/{review.FunctionalityScore10}/{review.CreativityScore10}/{review.PromptFidelityScore10}){turnsTag}"
                        : (isQueried ? $"☆ Unbewertet{turnsTag}" : "⏳ Nicht abgefragt");
                    var requeryCount = archivedItem?.RequeryCount ?? 0;
                    var requeryNote = archivedItem?.RequeryNote;
                    if (requeryCount > 0) combinedText = $"{combinedText} · ↻{requeryCount}";

                    var fileStats = diskArt is not null && diskArt.FileCount > 0
                        ? $"{diskArt.FileCount} Datei(en) · {(diskArt.TotalBytes / 1024.0).ToString("0.0", inv)} KB · {(hasExe ? "EXE + Workbench bereit" : (hasWeb ? "Workbench bereit" : "Workspace vorhanden"))}"
                        : (isQueried ? "Abgefragt — kein Artefakt-Ordner gefunden" : "Noch keine Dateien erzeugt");
                    if (requeryCount > 0 && !string.IsNullOrWhiteSpace(requeryNote))
                    {
                        fileStats = $"{fileStats} · {requeryNote}";
                    }

                    _oneShotTaskItems.Add(new OneShotStudioTaskItem
                    {
                        PillarId = PillarId.AgenticHarness,
                        TaskId = agTask.Id,
                        Slug = agTask.Slug,
                        Title = agTask.Title,
                        Summary = summaryText,
                        ControlsHint = controlsHint,
                        ArtifactType = isCpp ? "cpp20_win32" : "agentic_workbench",
                        ArtifactTypeBadge = typeBadge,
                        IsQueried = isQueried,
                        IsPlayable = isPlayable || (isCpp && hasSource),
                        IsCpp = isCpp,
                        HasSource = hasSource,
                        AutoScoreBps = autoBps,
                        AutoScoreDisplay = !isQueried ? "Fehlt" : (isErrorStatus ? "Error" : $"Auto {(autoBps / 100.0).ToString("0.0", inv)}%"),
                        HasManualReview = hasReview,
                        ManualScoreBps = review?.OverallScoreBps ?? 0L,
                        ManualScoreDisplay = hasReview ? $"★ {(review!.OverallScoreBps / 100.0).ToString("0.0", inv)}%" : "Unbewertet",
                        CombinedBadgeText = combinedText,
                        StatusCategory = statusCat,
                        PreviewImage = previewImg,
                        PlaceholderGlyph = glyph,
                        PlaceholderText = placeholder,
                        TaskFolderPath = taskFolder,
                        EntryFilePath = hasExe ? entryPath : webPath,
                        SourceFilePath = sourcePath,
                        WebInspectorFilePath = webPath,
                        FileStatsDisplay = fileStats,
                        PlayButtonText = hasExe ? "▶ EXE" : "▶ Workbench",
                        RubricRows = rubricRows,
                        ExistingReview = review,
                        ErrorDetail = null,
                        RequeryCount = requeryCount,
                        RequeryNote = requeryNote
                    });
                }
            }

            var recalculatedOs = (diag ?? new OneShotDiagnosticsSummary
            {
                PillarScoreBps = rec.PillarScores.TryGetValue(PillarId.OneShotRepo, out var ps2) ? ps2.ScoreBps : 0L,
                TotalItems = itemScores.Count,
                TaskScoresBps = itemScores.ToDictionary(kv => kv.Key, kv => kv.Value.ScoreBps, StringComparer.OrdinalIgnoreCase)
            }) with
            {
                ManualReviews = mergedReviews
            };
            recalculatedOs = recalculatedOs.WithRecalculatedScores();

            var recalculatedAg = (agDiag ?? new AgenticDiagnosticsSummary
            {
                PillarScoreBps = rec.PillarScores.TryGetValue(PillarId.AgenticHarness, out var aps2) ? aps2.ScoreBps : 0L,
                TotalTasks = agItemScores.Count,
                TaskScoresBps = agItemScores.ToDictionary(kv => kv.Key, kv => kv.Value.ScoreBps, StringComparer.OrdinalIgnoreCase)
            }) with
            {
                ManualReviews = mergedAgReviews
            };
            recalculatedAg = recalculatedAg.WithRecalculatedScores();

            if (filterMode == "agentic")
            {
                OneShotSummaryAutoPill.Text = recalculatedAg.TotalTasks > 0
                    ? $"Agentic Auto Ø: {LiveTaskRow.FormatPct(recalculatedAg.PillarScoreBps)}"
                    : "Agentic Auto Ø: —";
                OneShotSummaryManualPill.Text = recalculatedAg.ManualMeanScoreBps is long agMan
                    ? $"Agentic ★ Ø: {LiveTaskRow.FormatPct(agMan)} ({recalculatedAg.ManualReviewedCount}/{recalculatedAg.TotalTasks})"
                    : $"Agentic ★ Ø: — (0/{recalculatedAg.TotalTasks})";
                OneShotSummaryEffectivePill.Text = recalculatedAg.TotalTasks > 0
                    ? $"Human-Preferred: {LiveTaskRow.FormatPct(recalculatedAg.HumanPreferredPillarScoreBps)}"
                    : "Human-Preferred: —";
            }
            else if (filterMode == "oneshot")
            {
                OneShotSummaryAutoPill.Text = recalculatedOs.TotalItems > 0
                    ? $"One-Shot Auto Ø: {LiveTaskRow.FormatPct(recalculatedOs.PillarScoreBps)}"
                    : "One-Shot Auto Ø: —";
                OneShotSummaryManualPill.Text = recalculatedOs.ManualMeanScoreBps is long osMan
                    ? $"One-Shot ★ Ø: {LiveTaskRow.FormatPct(osMan)} ({recalculatedOs.ManualReviewedCount}/{recalculatedOs.TotalItems})"
                    : $"One-Shot ★ Ø: — (0/{recalculatedOs.TotalItems})";
                OneShotSummaryEffectivePill.Text = recalculatedOs.TotalItems > 0
                    ? $"Human-Preferred: {LiveTaskRow.FormatPct(recalculatedOs.HumanPreferredPillarScoreBps)}"
                    : "Human-Preferred: —";
            }
            else
            {
                var totRev = recalculatedOs.ManualReviewedCount + recalculatedAg.ManualReviewedCount;
                var totTasks = recalculatedOs.TotalItems + recalculatedAg.TotalTasks;
                OneShotSummaryAutoPill.Text = $"OS {LiveTaskRow.FormatPct(recalculatedOs.PillarScoreBps)} · AG {(recalculatedAg.TotalTasks > 0 ? LiveTaskRow.FormatPct(recalculatedAg.PillarScoreBps) : "—")}";
                OneShotSummaryManualPill.Text = $"Manuell ★: {totRev}/{Math.Max(totRev, totTasks)} bewertet";
                OneShotSummaryEffectivePill.Text = $"Human-Pref: OS {LiveTaskRow.FormatPct(recalculatedOs.HumanPreferredPillarScoreBps)} · AG {(recalculatedAg.TotalTasks > 0 ? LiveTaskRow.FormatPct(recalculatedAg.HumanPreferredPillarScoreBps) : "—")}";
            }
            OneShotSummaryPlayablePill.Text = $"Testbar: {playableCount}/{visibleCatalogCount}";

            var nextIdx = !string.IsNullOrWhiteSpace(selectedTaskId)
                ? _oneShotTaskItems.ToList().FindIndex(x => string.Equals(x.TaskId, selectedTaskId, StringComparison.OrdinalIgnoreCase))
                : -1;
            OneShotTasksListBox.SelectedIndex = nextIdx >= 0 ? nextIdx : (_oneShotTaskItems.Count > 0 ? 0 : -1);
        }
        finally
        {
            _isRefreshingOneShotTasks = false;
        }

        DisplaySelectedOneShotTask(earlyExit ? false : preserveUnsavedManualInputs);
    }

    private void OneShotTasksListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isRefreshingOneShotTasks)
        {
            DisplaySelectedOneShotTask();
        }
    }

    private void DisplaySelectedOneShotTask(bool preserveUnsavedManualInputs = false)
    {
        _oneShotRubricRows.Clear();

        if (OneShotTasksListBox.SelectedItem is not OneShotStudioTaskItem item)
        {
            _lastStudioDisplayedKey = null;
            OneShotDetailTitle.Text = "One-Shot Aufgabe wählen";
            OneShotDetailSummary.Text = "Wählen Sie links eine der 6 Original-Aufgaben aus, um Screenshot, Quelltext und Live-Test zu öffnen.";
            OneShotDetailControlsHint.Text = string.Empty;
            OneShotDetailAutoBadge.Text = "Auto: —";
            OneShotDetailManualBadge.Text = "★ Manuell: —";
            OneShotDetailFileStatsText.Text = "Artefakt-Dateien: —";
            OneShotDetailPreviewImage.Source = null;
            OneShotDetailPlaceholderText.Text = "Kein Lauf oder Task ausgewählt.";
            OneShotDetailPlaceholderText.Visibility = Visibility.Visible;
            PlayOneShotButton.IsEnabled = false;
            OpenWebWorkbenchButton.Visibility = Visibility.Collapsed;
            CompareSideBySideOneShotButton.IsEnabled = false;
            CompileCppOneShotButton.Visibility = Visibility.Collapsed;
            RerunSingleOneShotButton.IsEnabled = false;
            RevealOneShotExplorerButton.IsEnabled = false;
            JumpOneShotRawButton.IsEnabled = false;
            SaveManualReviewButton.IsEnabled = false;
            ResetManualReviewButton.IsEnabled = false;
            OneShotAutoStatusNoteText.Text = string.Empty;
            return;
        }

        var studioKey = $"{(OneShotRunComboBox.SelectedItem as ArchivedRunChoice)?.RecordId}|{item.TaskId}";
        var keepManualInputs = preserveUnsavedManualInputs && string.Equals(_lastStudioDisplayedKey, studioKey, StringComparison.OrdinalIgnoreCase);
        _lastStudioDisplayedKey = studioKey;

        OneShotDetailTitle.Text = $"{item.TaskId} · {item.Title} ({item.ArtifactTypeBadge})";
        OneShotDetailSummary.Text = item.Summary;
        OneShotDetailControlsHint.Text = item.ControlsHint;
        OneShotDetailAutoBadge.Text = item.AutoScoreDisplay;
        OneShotDetailManualBadge.Text = item.HasManualReview ? item.ManualScoreDisplay : "☆ Unbewertet";
        OneShotDetailFileStatsText.Text = item.FileStatsDisplay;
        OneShotDetailPreviewImage.Source = item.PreviewImage;
        OneShotDetailPlaceholderText.Text = item.PlaceholderText;
        OneShotDetailPlaceholderText.Visibility = item.HasPreviewImage ? Visibility.Collapsed : Visibility.Visible;

        var isAgWorkbench = string.Equals(item.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase) && !item.IsCpp;
        PlayOneShotButton.Content = item.IsCpp
            ? "▶ Natives Skate-Game (EXE) starten"
            : (isAgWorkbench ? "▶ Live-Workbench im Browser testen" : "▶ Live im Browser testen (Lokal-Server)");
        PlayOneShotButton.IsEnabled = item.IsPlayable;
        var hasExtraWorkbench = item.IsCpp && !string.IsNullOrWhiteSpace(item.WebInspectorFilePath) && File.Exists(item.WebInspectorFilePath);
        OpenWebWorkbenchButton.Visibility = hasExtraWorkbench ? Visibility.Visible : Visibility.Collapsed;
        CompileCppOneShotButton.Visibility = item.IsCpp && item.HasSource ? Visibility.Visible : Visibility.Collapsed;
        RerunSingleOneShotButton.IsEnabled = !_isRunning;
        RevealOneShotExplorerButton.IsEnabled = !string.IsNullOrWhiteSpace(item.TaskFolderPath) && Directory.Exists(item.TaskFolderPath);
        JumpOneShotRawButton.IsEnabled = item.IsQueried;

        var compareId = GetSelectedComboValue<string?>(OneShotCompareRunComboBox, null);
        var hasCompare = !string.IsNullOrWhiteSpace(compareId)
                         && !string.Equals(compareId, (OneShotRunComboBox.SelectedItem as ArchivedRunChoice)?.RecordId, StringComparison.OrdinalIgnoreCase);
        CompareSideBySideOneShotButton.IsEnabled = hasCompare && item.IsPlayable;

        foreach (var row in item.RubricRows)
        {
            _oneShotRubricRows.Add(row);
        }
        OneShotAutoStatusNoteText.Text = item.RubricRows.Count > 0
            ? $"{item.RubricRows.Count(r => r.Passed)}/{item.RubricRows.Count} Checks bestanden"
            : (item.IsQueried
                ? (!string.IsNullOrWhiteSpace(item.ErrorDetail)
                    ? $"Fehler: {item.ErrorDetail}"
                    : "Keine Check-Aufschlüsselung gespeichert (siehe </> Code & Prompt)")
                : "Noch nicht ausgeführt");

        if (!keepManualInputs)
        {
            _isUpdatingManualSliders = true;
            try
            {
                if (item.ExistingReview is { } rev)
                {
                    ManualVisualSlider.Value = rev.VisualDesignScore10;
                    ManualFuncSlider.Value = rev.FunctionalityScore10;
                    ManualCreativitySlider.Value = rev.CreativityScore10;
                    ManualFidelitySlider.Value = rev.PromptFidelityScore10;
                    ManualNotesTextBox.Text = rev.Notes;
                    ManualSavedStatusText.Text = $"Gespeichert am {rev.ReviewedAt.LocalDateTime:yyyy-MM-dd HH:mm}";
                }
                else
                {
                    ManualVisualSlider.Value = 8;
                    ManualFuncSlider.Value = 8;
                    ManualCreativitySlider.Value = 8;
                    ManualFidelitySlider.Value = 8;
                    ManualNotesTextBox.Text = string.Empty;
                    ManualSavedStatusText.Text = "Noch keine Bewertung gespeichert (Regler = Standardvorschlag 8/10)";
                }
            }
            finally
            {
                _isUpdatingManualSliders = false;
            }

            UpdateManualSliderReadouts();
        }

        SaveManualReviewButton.IsEnabled = true;
        ResetManualReviewButton.IsEnabled = item.HasManualReview;
    }

    private void ManualSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isUpdatingManualSliders && IsLoaded)
        {
            UpdateManualSliderReadouts();
        }
    }

    private void ManualPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
        {
            val = Math.Clamp(val, 0, 10);
            _isUpdatingManualSliders = true;
            try
            {
                ManualVisualSlider.Value = val;
                ManualFuncSlider.Value = val;
                ManualCreativitySlider.Value = val;
                ManualFidelitySlider.Value = val;
            }
            finally
            {
                _isUpdatingManualSliders = false;
            }
            UpdateManualSliderReadouts();
        }
    }

    private void UpdateManualSliderReadouts()
    {
        var v = (int)Math.Round(ManualVisualSlider.Value);
        var f = (int)Math.Round(ManualFuncSlider.Value);
        var c = (int)Math.Round(ManualCreativitySlider.Value);
        var p = (int)Math.Round(ManualFidelitySlider.Value);
        ManualVisualValueText.Text = $"{v} / 10";
        ManualFuncValueText.Text = $"{f} / 10";
        ManualCreativityValueText.Text = $"{c} / 10";
        ManualFidelityValueText.Text = $"{p} / 10";

        var overall = OneShotManualReview.ComputeOverallBps(v, f, c, p);
        ManualOverallPreviewText.Text = $"★ Gesamt: {LiveTaskRow.FormatPct(overall)}";
    }

    private async void OneShotQuickPlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string taskId)
        {
            var match = _oneShotTaskItems.FirstOrDefault(x => string.Equals(x.TaskId, taskId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                OneShotTasksListBox.SelectedItem = match;
                await LaunchOneShotTaskAsync(match, OneShotRunComboBox.SelectedItem as ArchivedRunChoice);
            }
        }
    }

    private async void PlayOneShotButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotTasksListBox.SelectedItem is OneShotStudioTaskItem item)
        {
            await LaunchOneShotTaskAsync(item, OneShotRunComboBox.SelectedItem as ArchivedRunChoice);
        }
    }

    private void OpenWebWorkbenchButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotTasksListBox.SelectedItem is OneShotStudioTaskItem item
            && !string.IsNullOrWhiteSpace(item.TaskFolderPath)
            && File.Exists(Path.Combine(item.TaskFolderPath, "index.html")))
        {
            var url = GetOrStartStaticPreviewUrl(item.TaskFolderPath, "index.html");
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            RunStatusTextBlock.Text = $"Workbench im Browser geöffnet: {url}";
        }
    }

    private async void CompareSideBySideOneShotButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotTasksListBox.SelectedItem is not OneShotStudioTaskItem itemA)
        {
            return;
        }

        var choiceA = OneShotRunComboBox.SelectedItem as ArchivedRunChoice;
        var compareId = GetSelectedComboValue<string?>(OneShotCompareRunComboBox, null);
        var recB = !string.IsNullOrWhiteSpace(compareId)
            ? _archiveRecords.FirstOrDefault(r => string.Equals(r.RecordId, compareId, StringComparison.OrdinalIgnoreCase))
            : null;
        if (choiceA is null || recB is null)
        {
            return;
        }

        await LaunchOneShotTaskAsync(itemA, choiceA);

        var runDirB = OneShotArtifactStore.ResolveRunDirectory(recB, _paths);
        var isAgentic = string.Equals(itemA.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase);
        var folderB = !string.IsNullOrWhiteSpace(runDirB)
            ? (isAgentic
                ? OneShotArtifactStore.GetAgenticTaskFolderPath(runDirB, itemA.TaskId, itemA.Slug)
                : OneShotArtifactStore.GetTaskFolderPath(runDirB, itemA.TaskId, itemA.Slug))
            : string.Empty;
        if (string.IsNullOrWhiteSpace(folderB) || !Directory.Exists(folderB))
        {
            MessageBox.Show(this, $"Lauf B ({recB.ModelFamily}) enthält kein gespeichertes Artefakt für {itemA.TaskId}.", "Kein Artefakt in Lauf B", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (itemA.IsCpp)
        {
            var exeB = Path.Combine(folderB, "skategame.exe");
            if (File.Exists(exeB))
            {
                Process.Start(new ProcessStartInfo(exeB) { WorkingDirectory = folderB, UseShellExecute = true });
            }
            else if (File.Exists(Path.Combine(folderB, "index.html")))
            {
                var urlB = GetOrStartStaticPreviewUrl(folderB, "index.html");
                Process.Start(new ProcessStartInfo(urlB) { UseShellExecute = true });
            }
            else
            {
                MessageBox.Show(this, $"In Lauf B existiert für {itemA.TaskId} keine kompilierte skategame.exe.", "Keine EXE in Lauf B", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        else
        {
            var indexB = Path.Combine(folderB, "index.html");
            if (File.Exists(indexB))
            {
                var urlB = GetOrStartStaticPreviewUrl(folderB, "index.html");
                Process.Start(new ProcessStartInfo(urlB) { UseShellExecute = true });
            }
        }
    }

    private async Task LaunchOneShotTaskAsync(OneShotStudioTaskItem item, ArchivedRunChoice? choice)
    {
        try
        {
            if (item.IsCpp)
            {
                var exePath = item.EntryFilePath;
                if ((string.IsNullOrWhiteSpace(exePath) || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exePath))
                    && item.HasSource && choice is not null)
                {
                    var suite = GetOrLoadSuite();
                    if (suite is not null)
                    {
                        var toolchain = _toolchain ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: _shutdownCts.Token);
                        RunStatusTextBlock.Text = $"Kompiliere {item.TaskId} (C++20 MSVC) vor dem Start...";
                        var isAg = string.Equals(item.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase);
                        var (compiled, log, updated) = isAg
                            ? await OneShotArtifactStore.TryCompileAgenticCppArtifactAsync(choice.Record, item.TaskId, suite, toolchain, _paths, _shutdownCts.Token)
                            : await OneShotArtifactStore.TryCompileCppArtifactAsync(choice.Record, item.TaskId, suite, toolchain, _paths, _shutdownCts.Token);
                        if (compiled)
                        {
                            _loadedDiskRunsByRecordId.Remove(updated.RecordId);
                            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false, selectRecordId: updated.RecordId);
                            exePath = Path.Combine(item.TaskFolderPath, "skategame.exe");
                        }
                        else
                        {
                            MessageBox.Show(this, $"C++20 Kompilierung fehlgeschlagen:\n\n{log}", "Kompilierfehler", MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(exePath) || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exePath))
                {
                    if (!string.IsNullOrWhiteSpace(item.TaskFolderPath) && File.Exists(Path.Combine(item.TaskFolderPath, "index.html")))
                    {
                        var wbUrl = GetOrStartStaticPreviewUrl(item.TaskFolderPath, "index.html");
                        Process.Start(new ProcessStartInfo(wbUrl) { UseShellExecute = true });
                        RunStatusTextBlock.Text = $"Workbench im Browser geöffnet: {wbUrl}";
                        return;
                    }
                    MessageBox.Show(this, "Keine ausführbare skategame.exe vorhanden.", "Nicht spielbar", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                Process.Start(new ProcessStartInfo(exePath)
                {
                    WorkingDirectory = item.TaskFolderPath,
                    UseShellExecute = true
                });
                RunStatusTextBlock.Text = $"Gestartet: {exePath}";
                return;
            }

            if (string.IsNullOrWhiteSpace(item.TaskFolderPath) || !File.Exists(Path.Combine(item.TaskFolderPath, "index.html")))
            {
                MessageBox.Show(this, "Keine index.html für diesen Task vorhanden.", "Kein Web-Artefakt", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var previewUrl = GetOrStartStaticPreviewUrl(item.TaskFolderPath, "index.html");
            Process.Start(new ProcessStartInfo(previewUrl) { UseShellExecute = true });
            RunStatusTextBlock.Text = $"Im Browser geöffnet: {previewUrl}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Start fehlgeschlagen:\n\n{ex.Message}", "Startfehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private string GetOrStartStaticPreviewUrl(string folderPath, string entryFile)
    {
        var fullDir = Path.GetFullPath(folderPath);
        if (!_oneShotPreviewServers.TryGetValue(fullDir, out var server))
        {
            server = new LocalStaticHttpServer(fullDir);
            _oneShotPreviewServers[fullDir] = server;
        }
        return $"{server.BaseUrl.TrimEnd('/')}/{entryFile.TrimStart('/')}";
    }

    private async void CompileCppOneShotButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice
            || OneShotTasksListBox.SelectedItem is not OneShotStudioTaskItem item)
        {
            return;
        }

        var suite = GetOrLoadSuite();
        if (suite is null)
        {
            return;
        }

        CompileCppOneShotButton.IsEnabled = false;
        try
        {
            var toolchain = _toolchain ?? await ToolchainLocator.DiscoverAsync(validateVersions: true, cancellationToken: _shutdownCts.Token);
            RunStatusTextBlock.Text = $"Kompiliere {item.TaskId} (C++20 MSVC)...";
            var isAg = string.Equals(item.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase);
            var (compiled, log, updated) = isAg
                ? await OneShotArtifactStore.TryCompileAgenticCppArtifactAsync(choice.Record, item.TaskId, suite, toolchain, _paths, _shutdownCts.Token)
                : await OneShotArtifactStore.TryCompileCppArtifactAsync(choice.Record, item.TaskId, suite, toolchain, _paths, _shutdownCts.Token);
            _loadedDiskRunsByRecordId.Remove(updated.RecordId);
            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false, selectRecordId: updated.RecordId);
            RefreshOneShotTasksForSelectedRun(item.TaskId);
            MessageBox.Show(
                this,
                compiled ? $"Kompilierung erfolgreich!\n\n{log}" : $"Kompilierung fehlgeschlagen:\n\n{log}",
                compiled ? "C++20 Build OK" : "C++20 Build fehlgeschlagen",
                MessageBoxButton.OK,
                compiled ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Fehler bei C++20 Kompilierung:\n\n{ex.Message}", "Build-Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            CompileCppOneShotButton.IsEnabled = true;
        }
    }

    private async void SaveManualReviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice
            || OneShotTasksListBox.SelectedItem is not OneShotStudioTaskItem item)
        {
            return;
        }

        var v = (int)Math.Round(ManualVisualSlider.Value);
        var f = (int)Math.Round(ManualFuncSlider.Value);
        var c = (int)Math.Round(ManualCreativitySlider.Value);
        var p = (int)Math.Round(ManualFidelitySlider.Value);
        var review = new OneShotManualReview
        {
            TaskId = item.TaskId,
            VisualDesignScore10 = v,
            FunctionalityScore10 = f,
            CreativityScore10 = c,
            PromptFidelityScore10 = p,
            OverallScoreBps = OneShotManualReview.ComputeOverallBps(v, f, c, p),
            Notes = ManualNotesTextBox.Text.Trim(),
            ReviewedAt = DateTimeOffset.UtcNow
        };

        SaveManualReviewButton.IsEnabled = false;
        try
        {
            var updated = await OneShotArtifactStore.SaveManualReviewAsync(choice.Record, review, _paths, regenerateHtml: true);
            _loadedDiskRunsByRecordId.Remove(updated.RecordId);
            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: true, selectRecordId: updated.RecordId);
            RefreshOneShotTasksForSelectedRun(item.TaskId);
            ManualSavedStatusText.Text = $"Gespeichert ★ {LiveTaskRow.FormatPct(review.OverallScoreBps)} (Archiv & HTML-Report aktualisiert)";
            RunStatusTextBlock.Text = $"Manuelle Bewertung gespeichert: {item.TaskId} = {LiveTaskRow.FormatPct(review.OverallScoreBps)} ({updated.ModelFamily})";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Speichern fehlgeschlagen:\n\n{ex.Message}", "Speicherfehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SaveManualReviewButton.IsEnabled = true;
        }
    }

    private async void ResetManualReviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice
            || OneShotTasksListBox.SelectedItem is not OneShotStudioTaskItem item)
        {
            return;
        }

        try
        {
            var updated = await OneShotArtifactStore.RemoveManualReviewAsync(choice.Record, item.TaskId, _paths, regenerateHtml: true);
            _loadedDiskRunsByRecordId.Remove(updated.RecordId);
            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: true, selectRecordId: updated.RecordId);
            RefreshOneShotTasksForSelectedRun(item.TaskId);
            RunStatusTextBlock.Text = $"Manuelle Bewertung für {item.TaskId} entfernt.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Entfernen fehlgeschlagen:\n\n{ex.Message}", "Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ImportOneShotReviewsButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice)
        {
            MessageBox.Show(this, "Bitte zuerst einen Lauf auswählen.", "Kein Lauf ausgewählt", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = "Manuelle One-Shot Bewertungen (JSON) importieren",
            Filter = "JSON-Dateien (*.json)|*.json|Alle Dateien (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var raw = await File.ReadAllTextAsync(dlg.FileName, Encoding.UTF8);
            var map = JsonSerializer.Deserialize<Dictionary<string, OneShotManualReview>>(raw, RunResultJsonOptions);
            if (map is null || map.Count == 0)
            {
                MessageBox.Show(this, "Keine gültigen Bewertungen in der JSON-Datei gefunden.", "Leerer Import", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var current = choice.Record;
            var keys = map.Keys.ToList();
            for (var i = 0; i < keys.Count; i++)
            {
                var k = keys[i];
                var rev = map[k];
                var normRev = rev with { TaskId = string.IsNullOrWhiteSpace(rev.TaskId) ? k : rev.TaskId };
                current = await OneShotArtifactStore.SaveManualReviewAsync(
                    current,
                    normRev,
                    _paths,
                    regenerateHtml: i == keys.Count - 1);
            }

            _loadedDiskRunsByRecordId.Remove(current.RecordId);
            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: true, selectRecordId: current.RecordId);
            RefreshOneShotTasksForSelectedRun();
            RunStatusTextBlock.Text = $"{map.Count} manuelle Bewertung(en) importiert & in HTML-Report übernommen.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"JSON-Import fehlgeschlagen:\n\n{ex.Message}", "Import-Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenOneShotFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice)
        {
            return;
        }

        var runDir = OneShotArtifactStore.ResolveRunDirectory(choice.Record, _paths);
        if (string.IsNullOrWhiteSpace(runDir))
        {
            MessageBox.Show(this, "Lauf-Verzeichnis nicht gefunden.", "Nicht gefunden", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var selectedItem = OneShotTasksListBox.SelectedItem as OneShotStudioTaskItem;
        var isAgSelected = selectedItem is not null && string.Equals(selectedItem.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase);
        var root = isAgSelected
            ? OneShotArtifactStore.GetAgenticRootPath(runDir)
            : OneShotArtifactStore.GetOneShotRootPath(runDir);
        Directory.CreateDirectory(root);
        Process.Start(new ProcessStartInfo(root) { UseShellExecute = true });
    }

    private void RevealOneShotExplorerButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotTasksListBox.SelectedItem is OneShotStudioTaskItem item
            && !string.IsNullOrWhiteSpace(item.TaskFolderPath)
            && Directory.Exists(item.TaskFolderPath))
        {
            Process.Start(new ProcessStartInfo(item.TaskFolderPath) { UseShellExecute = true });
        }
    }

    private void JumpOneShotRawButton_Click(object sender, RoutedEventArgs e)
    {
        if (OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice
            || OneShotTasksListBox.SelectedItem is not OneShotStudioTaskItem item)
        {
            return;
        }

        if (RawRunComboBox.ItemsSource is List<ArchivedRunChoice> rawRuns)
        {
            var idx = rawRuns.FindIndex(r => string.Equals(r.RecordId, choice.RecordId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                RawRunComboBox.SelectedIndex = idx;
            }
        }

        SelectRawItemByIds(item.PillarId, item.TaskId);
        MainTabControl.SelectedItem = RawOutputsTabItem;
    }

    private async void BackfillOneShotsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning || OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice)
        {
            return;
        }

        var missingOs = _oneShotTaskItems
            .Where(t => !t.IsQueried && string.Equals(t.PillarId, PillarId.OneShotRepo, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.TaskId)
            .ToList();
        var missingAg = _oneShotTaskItems
            .Where(t => !t.IsQueried && string.Equals(t.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.TaskId)
            .ToList();
        if (missingOs.Count == 0 && missingAg.Count == 0)
        {
            MessageBox.Show(this, "Alle sichtbaren One-Shot- und Agentic-Tests wurden in diesem Lauf bereits abgefragt. Einzelne Aufgaben können über '↻ Diesen Test neu abfragen' wiederholt werden.", "Vollständig", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var rec = choice.Record;
        if (missingOs.Count > 0)
        {
            await RunOneShotAugmentAsync(rec, missingOs);
            rec = _archiveRecords.FirstOrDefault(r => string.Equals(r.RecordId, rec.RecordId, StringComparison.OrdinalIgnoreCase)) ?? rec;
        }
        if (missingAg.Count > 0)
        {
            await RunAgenticAugmentAsync(rec, missingAg);
        }
    }

    private async void RerunSingleOneShotButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning
            || OneShotRunComboBox.SelectedItem is not ArchivedRunChoice choice
            || OneShotTasksListBox.SelectedItem is not OneShotStudioTaskItem item)
        {
            return;
        }

        if (string.Equals(item.PillarId, PillarId.AgenticHarness, StringComparison.OrdinalIgnoreCase))
        {
            await RunAgenticAugmentAsync(choice.Record, [item.TaskId]);
        }
        else
        {
            await RunOneShotAugmentAsync(choice.Record, [item.TaskId]);
        }
    }

    private async Task RunAgenticAugmentAsync(ArchivedRunRecord rec, IReadOnlyList<string> taskIds)
    {
        if (!TryBuildBenchmarkOptions(requireModel: false, out var baseOptions, out var error) || baseOptions is null)
        {
            MessageBox.Show(this, error ?? "Ungültige Server-Optionen.", "Server prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var targetModel = !string.IsNullOrWhiteSpace(rec.ModelId)
            ? rec.ModelId
            : (ModelComboBox.Text?.Trim() ?? baseOptions.Model);
        var endpointOptions = baseOptions with { Model = targetModel };

        SetRunningState(isRunning: true, isCampaign: false);
        _manualAbortCts?.Dispose();
        _manualAbortCts = new CancellationTokenSource();
        _streamFlushTimer.Start();
        RunProgressBar.Value = 10;
        RunStatusTextBlock.Text = $"Frage Agentic Tasks [{string.Join(", ", taskIds)}] für {rec.ModelFamily} ab...";

        var streamProgress = new QueuedProgress<ChatStreamDelta>(_streamQueue);
        try
        {
            var updated = await Task.Run(async () =>
            {
                void OnProgress(string msg) => Dispatcher.BeginInvoke(() =>
                {
                    RunStatusTextBlock.Text = msg;
                    AppendConsoleLine($"[AGENTIC] {msg}");
                });

                void OnItemCompleted(PillarItemResult item) => Dispatcher.BeginInvoke(() =>
                {
                    _activeRunCompletedCount++;
                    RunProgressBar.Value = Math.Min(95.0, (_activeRunCompletedCount / (double)Math.Max(1, taskIds.Count)) * 95.0);
                });

                _activeRunCompletedCount = 0;
                return await BenchmarkRunner.AugmentArchivedRunWithAgenticAsync(
                    rec,
                    taskIds,
                    endpointOptions,
                    _paths,
                    OnProgress,
                    streamProgress,
                    OnItemCompleted,
                    _shutdownCts.Token,
                    _manualAbortCts.Token).ConfigureAwait(false);
            }, _shutdownCts.Token);

            _loadedDiskRunsByRecordId.Remove(updated.RecordId);
            _inMemoryRunsByRecordId.Remove(updated.RecordId);
            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: true, selectRecordId: updated.RecordId);
            RefreshOneShotTasksForSelectedRun(taskIds.FirstOrDefault());
            RunProgressBar.Value = 100;
            RunStatusTextBlock.Text = $"Agentic Ergänzung abgeschlossen: {updated.ModelFamily} ({string.Join(", ", taskIds)}).";
        }
        catch (OperationCanceledException)
        {
            RunStatusTextBlock.Text = "Agentic Abfrage abgebrochen.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Agentic Abfrage fehlgeschlagen:\n\n{ex.Message}\n\nStellen Sie sicher, dass der LLM-Server unter '{endpointOptions.ServerUrl}' läuft.", "Abfrage-Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
            RunStatusTextBlock.Text = $"Agentic Fehler: {ex.Message}";
        }
        finally
        {
            _streamFlushTimer.Stop();
            FlushStreamQueue();
            SetRunningState(isRunning: false, isCampaign: false);
        }
    }

    private async Task RunOneShotAugmentAsync(ArchivedRunRecord rec, IReadOnlyList<string> taskIds)
    {
        if (!TryBuildBenchmarkOptions(requireModel: false, out var baseOptions, out var error) || baseOptions is null)
        {
            MessageBox.Show(this, error ?? "Ungültige Server-Optionen.", "Server prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var targetModel = !string.IsNullOrWhiteSpace(rec.ModelId)
            ? rec.ModelId
            : (ModelComboBox.Text?.Trim() ?? baseOptions.Model);
        var endpointOptions = baseOptions with { Model = targetModel };

        SetRunningState(isRunning: true, isCampaign: false);
        _manualAbortCts?.Dispose();
        _manualAbortCts = new CancellationTokenSource();
        _streamFlushTimer.Start();
        RunProgressBar.Value = 10;
        RunStatusTextBlock.Text = $"Frage One-Shot Tasks [{string.Join(", ", taskIds)}] für {rec.ModelFamily} ab...";

        var streamProgress = new QueuedProgress<ChatStreamDelta>(_streamQueue);
        try
        {
            var updated = await Task.Run(async () =>
            {
                void OnProgress(string msg) => Dispatcher.BeginInvoke(() =>
                {
                    RunStatusTextBlock.Text = msg;
                    AppendConsoleLine($"[ONE-SHOT] {msg}");
                });

                void OnItemCompleted(PillarItemResult item) => Dispatcher.BeginInvoke(() =>
                {
                    _activeRunCompletedCount++;
                    RunProgressBar.Value = Math.Min(95.0, (_activeRunCompletedCount / (double)Math.Max(1, taskIds.Count)) * 95.0);
                });

                _activeRunCompletedCount = 0;
                return await BenchmarkRunner.AugmentArchivedRunWithOneShotAsync(
                    rec,
                    taskIds,
                    endpointOptions,
                    _paths,
                    OnProgress,
                    streamProgress,
                    OnItemCompleted,
                    _shutdownCts.Token,
                    _manualAbortCts.Token).ConfigureAwait(false);
            }, _shutdownCts.Token);

            _loadedDiskRunsByRecordId.Remove(updated.RecordId);
            _inMemoryRunsByRecordId.Remove(updated.RecordId);
            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: true, selectRecordId: updated.RecordId);
            RefreshOneShotTasksForSelectedRun(taskIds.FirstOrDefault());
            RunProgressBar.Value = 100;
            RunStatusTextBlock.Text = $"One-Shot Ergänzung abgeschlossen: {updated.ModelFamily} ({string.Join(", ", taskIds)}).";
        }
        catch (OperationCanceledException)
        {
            RunStatusTextBlock.Text = "One-Shot Abfrage abgebrochen.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"One-Shot Abfrage fehlgeschlagen:\n\n{ex.Message}\n\nStellen Sie sicher, dass der LLM-Server unter '{endpointOptions.ServerUrl}' läuft.", "Abfrage-Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
            RunStatusTextBlock.Text = $"One-Shot Fehler: {ex.Message}";
        }
        finally
        {
            _streamFlushTimer.Stop();
            FlushStreamQueue();
            SetRunningState(isRunning: false, isCampaign: false);
        }
    }

    private static ImageSource? LoadBitmapNonLocking(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(filePath);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // ==================== TAB 3: CHARTS & REASONING SCALING ====================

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

        // Build Reasoning Scaling Cohorts (include live in-progress runs alongside completed runs).
        var scopedForCohorts = candidateRecords.Any(r => !r.IsHistoricalImport && (r.IsComplete || r.Items.Count > 0 || r.PillarScores.Count > 0))
            ? candidateRecords.Where(r => !r.IsHistoricalImport && (r.IsComplete || r.Items.Count > 0 || r.PillarScores.Count > 0)).ToList()
            : candidateRecords;

        var cohorts = ComparisonReport.BuildReasoningScalingCohorts(scopedForCohorts);
        if (cohorts.Count == 0 && !string.IsNullOrWhiteSpace(modelFocus))
        {
            var allLiveOrComplete = _archiveRecords.Any(r => !r.IsHistoricalImport && (r.IsComplete || r.Items.Count > 0 || r.PillarScores.Count > 0))
                ? _archiveRecords.Where(r => !r.IsHistoricalImport && (r.IsComplete || r.Items.Count > 0 || r.PillarScores.Count > 0)).ToList()
                : _archiveRecords;
            cohorts = ComparisonReport.BuildReasoningScalingCohorts(allLiveOrComplete);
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
            var rep = string.IsNullOrWhiteSpace(modelFocus)
                ? candidateRecords.OrderByDescending(r => r.CompletedAt).ThenByDescending(r => r.IsComplete).First()
                : candidateRecords.OrderByDescending(r => r.IsComplete).ThenByDescending(r => r.CompletedAt).First();
            UpdateSubBreakdowns(rep);
        }
        else
        {
            UpdateSubBreakdownsCore("Keine Daten", null, null, null, null, null, null);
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
            PairedDiffVectorChart.SetComparison(null);
            return;
        }

        var result = ComparisonReport.ComputePairedComparison(choiceA.Record, choiceB.Record, choiceA.PairLabel, choiceB.PairLabel);
        var inv = CultureInfo.InvariantCulture;
        PairedDiffVectorChart.SetComparison(result);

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
            if (ReferenceEquals(sender, ArchiveScopeComboBox))
            {
                _userManuallySelectedArchiveScope = true;
            }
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
        _loadedDiskRunsByRecordId.Clear();
        if (!_isRunning)
        {
            _inMemoryRunsByRecordId.Clear();
        }
        await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: !_isRunning);
        RunStatusTextBlock.Text = $"Archiv neu geladen ({_archiveRecords.Count} Läufe).";
    }

    private async void LoadSelectedRunButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadSelectedLeaderboardRunAsync();
    }

    private async void BackfillSkippedRulerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            return;
        }

        ArchivedRunRecord? rec = null;
        if (ArchiveLeaderboardDataGrid.SelectedItem is LeaderboardRow row)
        {
            rec = row.Entry.RepresentativeRecord;
        }
        else if (!string.IsNullOrWhiteSpace(_activeOverviewRecordId))
        {
            rec = _archiveRecords.FirstOrDefault(r =>
                string.Equals(r.RecordId, _activeOverviewRecordId, StringComparison.OrdinalIgnoreCase));
        }

        if (rec is null)
        {
            MessageBox.Show(this,
                "Bitte zuerst einen Archiv-Lauf in der Rangliste auswählen.",
                "Kein Lauf ausgewählt",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var skipped = rec.Items
            .Where(i => string.Equals(i.PillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase) && i.SkippedDueToContextLimit)
            .ToList();
        var executedRulerIds = rec.Items
            .Where(i => string.Equals(i.PillarId, PillarId.RulerCtx, StringComparison.OrdinalIgnoreCase) && !i.SkippedDueToContextLimit)
            .Select(i => i.ItemId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var suite = GetOrLoadSuite();
        var missingTasks = new List<(string ItemId, int TierTokens)>();
        var includesRuler = rec.SuiteProfile is SuiteProfileKind.OfficialFull or SuiteProfileKind.QuickScreening or SuiteProfileKind.RulerOnly;
        if (suite is not null && includesRuler)
        {
            var isQuick = rec.SuiteProfile == SuiteProfileKind.QuickScreening;
            foreach (var task in suite.RulerCtx.TaskMatrix)
            {
                if (isQuick && !task.QuickSubset)
                {
                    continue;
                }

                if (!executedRulerIds.Contains(task.Id) &&
                    skipped.All(s => !string.Equals(s.ItemId, task.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    missingTasks.Add((task.Id, task.TierTokens));
                }
            }
        }

        var totalToBackfill = skipped.Count + missingTasks.Count;
        if (totalToBackfill == 0)
        {
            MessageBox.Show(this,
                "Der ausgewählte Lauf hat keine wegen Kontext-Limit übersprungenen oder fehlenden RULER-Stufen.",
                "Keine offenen RULER-Stufen",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!TryBuildBenchmarkOptions(requireModel: false, out var baseOptions, out var error) || baseOptions is null)
        {
            MessageBox.Show(this, error ?? "Ungültige Server-Optionen.", "Server prüfen", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var tierLabels = skipped
            .Select(i => int.TryParse(i.Tier, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tok) ? tok : 0)
            .Concat(missingTasks.Select(m => m.TierTokens))
            .Where(t => t > 0)
            .Distinct()
            .OrderBy(t => t)
            .Select(t => ServerRuntimeInfo.FormatContextSize(t))
            .ToList();
        var tierSummary = tierLabels.Count > 0 ? string.Join(", ", tierLabels) : $"{totalToBackfill} Items";

        var targetModel = !string.IsNullOrWhiteSpace(rec.ModelId)
            ? rec.ModelId
            : (ModelComboBox.Text?.Trim() ?? baseOptions.Model);
        var endpointOptions = baseOptions with { Model = targetModel };

        var confirm = MessageBox.Show(
            this,
            $"Für '{rec.ModelFamily} ({rec.Quant})' [{rec.EffectiveReasoningLevel}] stehen {totalToBackfill} RULER-Tasks aus ({tierSummary}: {skipped.Count} geskippt, {missingTasks.Count} fehlend).\n\nStelle sicher, dass das Modell aktuell unter '{endpointOptions.ServerUrl}' mit ausreichend großem Kontext (n_ctx) geladen ist.\n\nNur die offenen RULER-Stufen jetzt nachholen und Lauf-Score/HTML-Dashboard aktualisieren?",
            "Offene RULER-Stufen nachholen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        SetRunningState(isRunning: true, isCampaign: false);
        _liveTaskRows.Clear();
        _liveCompletedItems.Clear();
        _activeRunCompletedCount = 0;
        _activeRunExpectedTotalItems = Math.Max(1, totalToBackfill);
        _consoleBuilder.Clear();
        _consoleInThinkingBlock = false;
        while (_streamQueue.TryDequeue(out _)) { }
        LiveStreamConsoleTextBox.Clear();
        ActiveRunContextLabel.Text = $"Live RULER-Nachholung: {rec.ModelFamily} ({rec.Quant}) · {tierSummary} · Reasoning: {rec.EffectiveReasoningLevel}";
        MainTabControl.SelectedItem = OverviewTabItem;
        _manualAbortCts?.Dispose();
        _manualAbortCts = new CancellationTokenSource();
        _streamFlushTimer.Start();
        RunProgressBar.Value = 0;
        RunStatusTextBlock.Text = $"Hole {totalToBackfill} offene RULER-Tasks ({tierSummary}) für {rec.ModelFamily} nach...";

        var streamProgress = new QueuedProgress<ChatStreamDelta>(_streamQueue);
        try
        {
            var updated = await Task.Run(async () =>
            {
                void OnProgress(string msg) => Dispatcher.BeginInvoke(() =>
                {
                    RunStatusTextBlock.Text = msg;
                    AppendConsoleLine($"[RULER-BACKFILL] {msg}");
                });

                void OnItemCompleted(PillarItemResult item) => Dispatcher.BeginInvoke(() =>
                    HandleLiveItemCompleted(item, rec.EffectiveReasoningLevel));

                return await BenchmarkRunner.AugmentArchivedRunWithSkippedRulerAsync(
                    rec,
                    endpointOptions,
                    _paths,
                    OnProgress,
                    streamProgress,
                    OnItemCompleted,
                    _shutdownCts.Token,
                    _manualAbortCts.Token).ConfigureAwait(false);
            }, _shutdownCts.Token);

            FlushStreamQueue();
            _loadedDiskRunsByRecordId.Remove(updated.RecordId);
            _inMemoryRunsByRecordId.Remove(updated.RecordId);
            await ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: true, selectRecordId: updated.RecordId);
            RunProgressBar.Value = 100;
            RunStatusTextBlock.Text = $"RULER-Nachholung abgeschlossen: {updated.ModelFamily} (Harmonic {LiveTaskRow.FormatPct(updated.CompositeHarmonicBps)}).";
        }
        catch (OperationCanceledException)
        {
            RunStatusTextBlock.Text = "RULER-Nachholung abgebrochen.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"RULER-Nachholung fehlgeschlagen:\n\n{ex.Message}",
                "RULER-Nachholung fehlgeschlagen",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            RunStatusTextBlock.Text = $"RULER-Nachholung Fehler: {ex.Message}";
        }
        finally
        {
            _streamFlushTimer.Stop();
            FlushStreamQueue();
            SetRunningState(isRunning: false, isCampaign: false);
        }
    }

    private async void ArchiveLeaderboardDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is null)
        {
            return;
        }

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

        if (OneShotRunComboBox.ItemsSource is List<ArchivedRunChoice> studioChoices)
        {
            var idxOs = studioChoices.FindIndex(c => string.Equals(c.RecordId, rec.RecordId, StringComparison.OrdinalIgnoreCase));
            if (idxOs >= 0)
            {
                OneShotRunComboBox.SelectedIndex = idxOs;
            }
        }

        MainTabControl.SelectedItem = OverviewTabItem;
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
                        else if (item.Status == CampaignItemStatus.Completed && !string.IsNullOrWhiteSpace(item.RecordId))
                        {
                            _loadedDiskRunsByRecordId.Remove(item.RecordId);
                            _ = ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false, selectRecordId: null, preserveStudioReviewEdits: true);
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
                        if (msg.StartsWith("Checkpoint saved after pillar 'oneshot_repo'", StringComparison.OrdinalIgnoreCase))
                        {
                            _loadedDiskRunsByRecordId.Clear();
                            _ = ReloadArchiveAsync(autoSelectDefaultScope: false, prefillOverviewFromLatest: false, selectRecordId: null, preserveStudioReviewEdits: true);
                        }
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
        BackfillOneShotsButton.IsEnabled = !isRunning;
        BackfillSkippedRulerButton.IsEnabled = !isRunning;
        RerunSingleOneShotButton.IsEnabled = !isRunning && OneShotTasksListBox.SelectedItem is not null;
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
            error = "Bitte mindestens eine RULER Kontext-Stufe (32k–1M) unter 'Optionen' aktivieren.";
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
            SuiteProfileKind.AgenticHarnessOnly => new[] { PillarId.AgenticHarness },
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
        if (OptTier768kCheck.IsChecked == true) tiers.Add(786_432);
        if (OptTier1024kCheck.IsChecked == true) tiers.Add(1_048_576);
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
        "agentic" or "agenticonly" or "agentic_harness" => SuiteProfileKind.AgenticHarnessOnly,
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
        SuiteProfileKind.AgenticHarnessOnly => "agentic",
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

    private void ResetOverviewColumnsButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var col in LiveTasksDataGrid.Columns)
        {
            col.SortDirection = null;
            var header = col.Header?.ToString();
            if (!string.IsNullOrWhiteSpace(header) && DefaultOverviewColumnWidths.TryGetValue(header, out var width))
            {
                col.Width = new DataGridLength(width);
            }
            else if (string.Equals(header, "Verifikation", StringComparison.Ordinal))
            {
                col.Width = DataGridLength.Auto;
            }
        }

        LiveTasksDataGrid.Items.SortDescriptions.Clear();
        LiveTasksDataGrid.Items.Refresh();
        _savedOverviewColumnWidths = null;
        var sv = FindVisualChild<ScrollViewer>(LiveTasksDataGrid);
        sv?.ScrollToHorizontalOffset(0);
        SaveSettingsSafe();
    }

    private void ApplySavedOverviewColumnWidths(Dictionary<string, double>? saved)
    {
        if (saved is null || saved.Count == 0)
        {
            return;
        }

        foreach (var col in LiveTasksDataGrid.Columns)
        {
            var header = col.Header?.ToString();
            if (!string.IsNullOrWhiteSpace(header)
                && saved.TryGetValue(header, out var w)
                && double.IsFinite(w)
                && w is >= 40.0 and <= 2400.0)
            {
                col.Width = new DataGridLength(w);
            }
        }
    }

    private Dictionary<string, double>? CaptureOverviewColumnWidths(Dictionary<string, double>? fallback)
    {
        if (!_overviewColumnsInitialized || LiveTasksDataGrid.Columns.Count == 0)
        {
            return fallback;
        }

        var widths = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var col in LiveTasksDataGrid.Columns)
        {
            var header = col.Header?.ToString();
            if (string.IsNullOrWhiteSpace(header) || !col.Width.IsAbsolute)
            {
                continue;
            }

            var w = Math.Round(col.Width.Value, 1);
            if (!double.IsFinite(w) || w < 40.0 || w > 2400.0)
            {
                continue;
            }

            if (DefaultOverviewColumnWidths.TryGetValue(header, out var def) && Math.Abs(w - def) < 0.5)
            {
                continue;
            }

            widths[header] = w;
        }

        return widths.Count > 0 ? widths : null;
    }

    private void DataGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0 || sender is not DataGrid dg || e.Delta == 0)
        {
            return;
        }

        var sv = FindVisualChild<ScrollViewer>(dg);
        if (sv is null || sv.ScrollableWidth <= 0)
        {
            return;
        }

        var nextOffset = Math.Clamp(sv.HorizontalOffset - (e.Delta / 120.0) * 48.0, 0, sv.ScrollableWidth);
        sv.ScrollToHorizontalOffset(nextOffset);
        e.Handled = true;
    }

    private IntPtr WndProcHorizontalWheel(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmMouseHWheel)
        {
            return IntPtr.Zero;
        }

        var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
        if (delta == 0)
        {
            return IntPtr.Zero;
        }

        var sv = FindHorizontalScrollViewerAtCursor();
        if (sv is null)
        {
            return IntPtr.Zero;
        }

        var nextOffset = Math.Clamp(sv.HorizontalOffset + (delta / 120.0) * 48.0, 0, sv.ScrollableWidth);
        sv.ScrollToHorizontalOffset(nextOffset);
        handled = true;
        return IntPtr.Zero;
    }

    private static ScrollViewer? FindHorizontalScrollViewerAtCursor()
    {
        var cur = Mouse.DirectlyOver as DependencyObject;
        while (cur is not null)
        {
            if (cur is ScrollViewer sv && sv.ScrollableWidth > 0)
            {
                return sv;
            }

            if (cur is DataGrid dg)
            {
                var dgScroll = FindVisualChild<ScrollViewer>(dg);
                if (dgScroll is not null && dgScroll.ScrollableWidth > 0)
                {
                    return dgScroll;
                }
            }

            cur = GetParentObject(cur);
        }

        return null;
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is Visual)
        {
            return VisualTreeHelper.GetParent(child);
        }

        return LogicalTreeHelper.GetParent(child);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? child) where T : DependencyObject
    {
        var cur = child;
        while (cur is not null)
        {
            if (cur is T match)
            {
                return match;
            }

            cur = GetParentObject(cur);
        }

        return null;
    }

    private sealed class QueuedProgress<T>(ConcurrentQueue<T> queue) : IProgress<T>
    {
        public void Report(T value) => queue.Enqueue(value);
    }
}

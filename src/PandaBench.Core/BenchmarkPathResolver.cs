namespace PandaBench.Core;

public sealed class BenchmarkPathResolutionOptions
{
    public string? CurrentDirectory { get; init; }
    public string? BaseDirectory { get; init; }
    public string? ExplicitAssetRoot { get; init; }
    public string? ExplicitDataRoot { get; init; }
    public bool IncludeRepositoryArchive { get; init; }
}

public sealed class BenchmarkPathSet
{
    public required string AssetRoot { get; init; }
    public required string DataRoot { get; init; }
    public required string RunsRoot { get; init; }
    public required string ArchiveRoot { get; init; }
    public required string SettingsFile { get; init; }
    public bool IsDefaultUserDataPool { get; init; }
    public bool EnableRepositoryArchive { get; init; }

    public string SuiteRoot => Path.Combine(AssetRoot, "benchmarks", BenchmarkDefaults.SuiteId);
    public string SuiteManifestPath => Path.Combine(SuiteRoot, "suite_manifest.json");
    public string CodeHybridTasksPath => Path.Combine(SuiteRoot, "code_hybrid", "tasks.json");
    public string RulerSpecPath => Path.Combine(SuiteRoot, "ruler_ctx", "ruler_spec.json");
    public string BfclScenariosPath => Path.Combine(SuiteRoot, "bfcl_tools", "scenarios.json");
    public string OneShotManifestPath => Path.Combine(SuiteRoot, "oneshot_repo", "oneshot_manifest.json");
    public string AgenticManifestPath => Path.Combine(SuiteRoot, "agentic_harness", "agentic_manifest.json");
    public string LegacyArchiveRoot => Path.Combine(AssetRoot, BenchmarkDefaults.DefaultArchiveFolderName);

    /// <summary>
    /// Tracked archive in a Git checkout (<c>&lt;AssetRoot&gt;/archive</c>). Null for isolated
    /// explicit data roots (unless opted in) and for standalone/portable asset folders without
    /// <c>.git</c>, where benchmark results remain exclusively in the shared per-user data pool.
    /// </summary>
    public string? RepositoryArchiveRoot => EnableRepositoryArchive
                                            && (Directory.Exists(Path.Combine(AssetRoot, ".git"))
                                                || File.Exists(Path.Combine(AssetRoot, ".git")))
        ? Path.Combine(AssetRoot, BenchmarkDefaults.RepositoryArchiveFolderName)
        : null;
}

/// <summary>
/// Resolves immutable benchmark assets separately from mutable per-user data.
/// </summary>
public static class BenchmarkPathResolver
{
    public const string AssetRootEnvironmentVariable = "PANDABENCH_ASSET_ROOT";
    public const string DataRootEnvironmentVariable = "PANDABENCH_DATA_ROOT";

    private static readonly string RequiredManifestRelativePath =
        Path.Combine("benchmarks", BenchmarkDefaults.SuiteId, "suite_manifest.json");

    public static BenchmarkPathSet Resolve(BenchmarkPathResolutionOptions? options = null)
    {
        options ??= new BenchmarkPathResolutionOptions();
        var currentDirectory = NormalizeDirectory(options.CurrentDirectory, Environment.CurrentDirectory);
        var baseDirectory = NormalizeDirectory(options.BaseDirectory, AppContext.BaseDirectory);
        var explicitAssetRoot = FirstNonEmpty(
            options.ExplicitAssetRoot,
            Environment.GetEnvironmentVariable(AssetRootEnvironmentVariable));
        var explicitDataRoot = FirstNonEmpty(
            options.ExplicitDataRoot,
            Environment.GetEnvironmentVariable(DataRootEnvironmentVariable));

        var dataRoot = ResolveDataRoot(explicitDataRoot, currentDirectory);
        var defaultUserDataRoot = ResolveDefaultUserDataRoot();
        var isDefaultUserDataPool = string.IsNullOrWhiteSpace(explicitDataRoot)
                                    && SamePath(dataRoot, defaultUserDataRoot);
        var enableRepositoryArchive = isDefaultUserDataPool || options.IncludeRepositoryArchive;
        var assetRoot = ResolveAssetRoot(
            explicitAssetRoot,
            currentDirectory,
            baseDirectory,
            dataRoot,
            includeProcessDirectoryFallback: string.IsNullOrWhiteSpace(options.BaseDirectory));
        return new BenchmarkPathSet
        {
            AssetRoot = assetRoot,
            DataRoot = dataRoot,
            RunsRoot = Path.Combine(dataRoot, "Runs"),
            ArchiveRoot = Path.Combine(dataRoot, BenchmarkDefaults.DefaultArchiveFolderName),
            SettingsFile = Path.Combine(dataRoot, "settings.json"),
            IsDefaultUserDataPool = isDefaultUserDataPool,
            EnableRepositoryArchive = enableRepositoryArchive
        };
    }

    public static string ResolveDataRoot(string? explicitDataRoot = null, string? currentDirectory = null)
    {
        currentDirectory = NormalizeDirectory(currentDirectory, Environment.CurrentDirectory);
        explicitDataRoot = FirstNonEmpty(
            explicitDataRoot,
            Environment.GetEnvironmentVariable(DataRootEnvironmentVariable));
        if (!string.IsNullOrWhiteSpace(explicitDataRoot))
        {
            return NormalizePath(explicitDataRoot, currentDirectory);
        }

        return ResolveDefaultUserDataRoot();
    }

    public static string ResolveDefaultUserDataRoot()
    {
        string baseDataDir;
        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            }

            if (string.IsNullOrWhiteSpace(localAppData))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                localAppData = string.IsNullOrWhiteSpace(home) ? Path.GetTempPath() : Path.Combine(home, "AppData", "Local");
            }

            baseDataDir = localAppData;
        }
        else
        {
            var xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(xdgDataHome))
            {
                baseDataDir = xdgDataHome.Trim();
            }
            else
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrWhiteSpace(home))
                {
                    home = Environment.GetEnvironmentVariable("HOME");
                }

                if (!string.IsNullOrWhiteSpace(home))
                {
                    baseDataDir = Path.Combine(home, ".local", "share");
                }
                else
                {
                    var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    baseDataDir = string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData;
                }
            }
        }

        return Path.GetFullPath(Path.Combine(baseDataDir, "PandaBench"));
    }

    public static bool IsAssetRoot(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var root = Path.GetFullPath(path);
            return File.Exists(Path.Combine(root, RequiredManifestRelativePath));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool TryCreateDataLocator(string absolutePath, string dataRoot, out string locator)
    {
        locator = string.Empty;
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
            var path = Path.GetFullPath(absolutePath);
            var relative = Path.GetRelativePath(root, path);
            if (relative == "."
                || Path.IsPathRooted(relative)
                || relative.Equals("..", StringComparison.Ordinal)
                || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                return false;
            }

            locator = relative.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool TryResolveDataLocator(string locator, string dataRoot, out string absolutePath)
    {
        absolutePath = string.Empty;
        if (string.IsNullOrWhiteSpace(locator) || Path.IsPathRooted(locator))
        {
            return false;
        }

        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
            var normalizedLocator = locator.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            var candidate = Path.GetFullPath(Path.Combine(root, normalizedLocator));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var rootWithSeparator = root + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(rootWithSeparator, comparison))
            {
                return false;
            }

            absolutePath = candidate;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool SamePath(string left, string right)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                comparison);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private const string BundledSuiteResourcePrefix = "BundledSuite/";

    private static string ResolveAssetRoot(
        string? explicitRoot,
        string currentDirectory,
        string baseDirectory,
        string dataRoot,
        bool includeProcessDirectoryFallback = true)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            var root = NormalizePath(explicitRoot, currentDirectory);
            if (!IsAssetRoot(root))
            {
                throw new DirectoryNotFoundException(
                    $"Explicit PandaBench asset root '{root}' is incomplete. Missing: {RequiredManifestRelativePath}");
            }

            return root;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var launchCandidates = new List<string>();
        if (includeProcessDirectoryFallback)
        {
            var processDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(processDir))
            {
                AddAncestors(launchCandidates, Path.GetFullPath(processDir));
            }
        }
        AddAncestors(launchCandidates, baseDirectory);
        AddAncestors(launchCandidates, currentDirectory);
        var launchRoot = SelectAssetRoot(launchCandidates, comparison);
        if (!string.IsNullOrWhiteSpace(launchRoot))
        {
            if (IsAssetRoot(baseDirectory)
                && !comparison.Equals(Path.TrimEndingDirectorySeparator(launchRoot), Path.TrimEndingDirectorySeparator(baseDirectory))
                && !ManifestIdentical(launchRoot, baseDirectory))
            {
                return baseDirectory;
            }

            return launchRoot;
        }

        var materialized = TryMaterializeBundledAssets(dataRoot);
        if (!string.IsNullOrWhiteSpace(materialized) && IsAssetRoot(materialized))
        {
            return materialized;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate PandaBench benchmark assets from current directory '{currentDirectory}' or application directory '{baseDirectory}'. "
            + $"Set {AssetRootEnvironmentVariable} to a folder containing {RequiredManifestRelativePath}.");
    }

    internal static string? TryMaterializeBundledAssets(string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            return null;
        }

        try
        {
            var assembly = typeof(BenchmarkPathResolver).Assembly;
            var resources = assembly.GetManifestResourceNames()
                .Where(name => name.StartsWith(BundledSuiteResourcePrefix, StringComparison.Ordinal))
                .ToList();
            if (resources.Count == 0)
            {
                return null;
            }

            var targetRoot = Path.GetFullPath(Path.Combine(dataRoot, "BundledAssets", BenchmarkDefaults.ToolVersion));
            var manifestResName = resources.FirstOrDefault(r =>
                r[BundledSuiteResourcePrefix.Length..].Replace('\\', '/')
                    .Equals($"benchmarks/{BenchmarkDefaults.SuiteId}/suite_manifest.json", StringComparison.OrdinalIgnoreCase));

            var needsRefresh = !IsAssetRoot(targetRoot);
            if (!needsRefresh && manifestResName is not null)
            {
                using var manifestStream = assembly.GetManifestResourceStream(manifestResName);
                if (manifestStream is not null)
                {
                    using var ms = new MemoryStream();
                    manifestStream.CopyTo(ms);
                    var diskManifest = Path.Combine(targetRoot, RequiredManifestRelativePath);
                    if (!File.Exists(diskManifest) || !File.ReadAllBytes(diskManifest).AsSpan().SequenceEqual(ms.ToArray()))
                    {
                        needsRefresh = true;
                    }
                }
            }

            if (needsRefresh)
            {
                foreach (var resName in resources)
                {
                    var relNormalized = resName[BundledSuiteResourcePrefix.Length..].Replace('\\', '/').TrimStart('/');
                    if (string.IsNullOrWhiteSpace(relNormalized) || relNormalized.Contains("..", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var destPath = Path.GetFullPath(Path.Combine(targetRoot, relNormalized.Replace('/', Path.DirectorySeparatorChar)));
                    var rootPrefix = Path.TrimEndingDirectorySeparator(targetRoot) + Path.DirectorySeparatorChar;
                    var pathComp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (!destPath.StartsWith(rootPrefix, pathComp))
                    {
                        continue;
                    }

                    var destDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrWhiteSpace(destDir))
                    {
                        Directory.CreateDirectory(destDir);
                    }

                    using var resStream = assembly.GetManifestResourceStream(resName);
                    if (resStream is null)
                    {
                        continue;
                    }

                    var tmpPath = destPath + $".tmp-{Guid.NewGuid():N}";
                    try
                    {
                        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            resStream.CopyTo(fs);
                        }

                        File.Move(tmpPath, destPath, overwrite: true);
                    }
                    finally
                    {
                        try
                        {
                            if (File.Exists(tmpPath))
                            {
                                File.Delete(tmpPath);
                            }
                        }
                        catch
                        {
                            // Best-effort cleanup only.
                        }
                    }
                }
            }

            return IsAssetRoot(targetRoot) ? targetRoot : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static bool ManifestIdentical(string left, string right)
    {
        try
        {
            var leftBytes = File.ReadAllBytes(Path.Combine(left, RequiredManifestRelativePath));
            var rightBytes = File.ReadAllBytes(Path.Combine(right, RequiredManifestRelativePath));
            return leftBytes.AsSpan().SequenceEqual(rightBytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? SelectAssetRoot(IEnumerable<string> candidates, StringComparer comparer)
    {
        var valid = candidates.Distinct(comparer).Where(IsAssetRoot).ToList();
        return valid.FirstOrDefault(path => Directory.Exists(Path.Combine(path, ".git"))
                                            || File.Exists(Path.Combine(path, "PandaBench.slnx")))
               ?? valid.FirstOrDefault();
    }

    private static void AddAncestors(List<string> candidates, string path)
    {
        var directory = new DirectoryInfo(path);
        while (directory is not null)
        {
            candidates.Add(directory.FullName);
            directory = directory.Parent;
        }
    }

    private static string NormalizeDirectory(string? value, string fallback)
    {
        var selected = string.IsNullOrWhiteSpace(value) ? fallback : value;
        return Path.GetFullPath(selected);
    }

    private static string NormalizePath(string value, string baseDirectory)
        => Path.IsPathRooted(value) ? Path.GetFullPath(value) : Path.GetFullPath(value, baseDirectory);

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
}

using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

public enum ToolStatus
{
    Available,
    Missing,
    InvalidStub,
    Error
}

public sealed record ToolProbeResult(
    string Name,
    ToolStatus Status,
    string? Path,
    string? Version,
    string Diagnostic)
{
    public bool Available => Status == ToolStatus.Available && !string.IsNullOrWhiteSpace(Path);
}

public sealed class ToolchainProbeOverrides
{
    public string? PythonPath { get; init; }
    public string? NodePath { get; init; }
    public string? DotNetPath { get; init; }
    public string? RustcPath { get; init; }
    public string? MsvcVcvarsPath { get; init; }
    public string? ClExePath { get; init; }
    public string? EdgeOrChromePath { get; init; }
    public string? LakePath { get; init; }
    public string? LeanPath { get; init; }
    public string? VsWherePath { get; init; }
    public IReadOnlyList<string>? SearchPathDirectories { get; init; }
}

public sealed class ToolchainInventory
{
    public required ToolProbeResult Python { get; init; }
    public required ToolProbeResult Node { get; init; }
    public required ToolProbeResult DotNet { get; init; }
    public required ToolProbeResult Rustc { get; init; }
    public required ToolProbeResult Msvc { get; init; }
    public required ToolProbeResult Browser { get; init; }
    public required ToolProbeResult Lake { get; init; }
    public required ToolProbeResult Lean { get; init; }

    public string? PythonPath => Python.Available ? Python.Path : null;
    public string? NodePath => Node.Available ? Node.Path : null;
    public string? DotNetPath => DotNet.Available ? DotNet.Path : null;
    public string? RustcPath => Rustc.Available ? Rustc.Path : null;
    public string? MsvcVcvarsPath { get; init; }
    public string? ClExePath { get; init; }
    public string? EdgeOrChromePath => Browser.Available ? Browser.Path : null;
    public string? LakePath => Lake.Available ? Lake.Path : null;
    public string? LeanPath => Lean.Available ? Lean.Path : null;
    public DateTimeOffset ProbedAt { get; init; } = DateTimeOffset.UtcNow;

    public IReadOnlyList<ToolProbeResult> AllTools =>
        [Python, Node, DotNet, Rustc, Msvc, Browser, Lake, Lean];
}

/// <summary>
/// Discovers and validates local execution toolchains required by PandaBench pillars
/// (Python, Node.js, .NET SDK, Rust, MSVC, Edge/Chrome, Lean 4 / Lake) while rejecting
/// Microsoft Store <c>WindowsApps</c> app-execution stubs.
/// </summary>
public static partial class ToolchainLocator
{
    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(5);

    public static ToolchainInventory Discover(
        bool validateVersions = true,
        ToolchainProbeOverrides? overrides = null)
    {
        var searchDirs = overrides?.SearchPathDirectories ?? GetPathDirectories();

        var leanWorkDir = ResolveLeanVerificationDirectory();
        var pythonTask = Task.Run(() => ProbePython(searchDirs, validateVersions, overrides?.PythonPath));
        var nodeTask = Task.Run(() => ProbeStandardCliTool("node", ["node.exe", "node"], GetExtraNodePaths(), "--version", searchDirs, validateVersions, overrides?.NodePath));
        var dotnetTask = Task.Run(() => ProbeStandardCliTool("dotnet", ["dotnet.exe", "dotnet"], GetExtraDotNetPaths(), "--version", searchDirs, validateVersions, overrides?.DotNetPath));
        var rustcTask = Task.Run(() => ProbeStandardCliTool("rustc", ["rustc.exe", "rustc"], GetExtraRustcPaths(), "--version", searchDirs, validateVersions, overrides?.RustcPath));
        var msvcTask = Task.Run(() => ProbeMsvc(searchDirs, validateVersions, overrides?.MsvcVcvarsPath, overrides?.ClExePath, overrides?.VsWherePath));
        var browserTask = Task.Run(() => ProbeBrowser(searchDirs, validateVersions, overrides?.EdgeOrChromePath));
        var lakeTask = Task.Run(() => ProbeStandardCliTool("lake", ["lake.exe", "lake"], GetExtraElanPaths("lake"), "--version", searchDirs, validateVersions, overrides?.LakePath, leanWorkDir));
        var leanTask = Task.Run(() => ProbeStandardCliTool("lean", ["lean.exe", "lean"], GetExtraElanPaths("lean"), "--version", searchDirs, validateVersions, overrides?.LeanPath, leanWorkDir));

        Task.WaitAll(pythonTask, nodeTask, dotnetTask, rustcTask, msvcTask, browserTask, lakeTask, leanTask);

        var (msvcResult, vcvarsPath, clPath) = msvcTask.Result;
        return new ToolchainInventory
        {
            Python = pythonTask.Result,
            Node = nodeTask.Result,
            DotNet = dotnetTask.Result,
            Rustc = rustcTask.Result,
            Msvc = msvcResult,
            MsvcVcvarsPath = vcvarsPath,
            ClExePath = clPath,
            Browser = browserTask.Result,
            Lake = lakeTask.Result,
            Lean = leanTask.Result,
            ProbedAt = DateTimeOffset.UtcNow
        };
    }

    public static Task<ToolchainInventory> DiscoverAsync(
        bool validateVersions = true,
        ToolchainProbeOverrides? overrides = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() => Discover(validateVersions, overrides), cancellationToken);

    public static bool IsWindowsAppsStubPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Replace('/', '\\');
        return normalized.Contains("\\Microsoft\\WindowsApps\\", StringComparison.OrdinalIgnoreCase)
               || normalized.EndsWith("\\Microsoft\\WindowsApps", StringComparison.OrdinalIgnoreCase);
    }

    private static ToolProbeResult ProbePython(
        IReadOnlyList<string> searchDirs,
        bool validateVersions,
        string? explicitPath)
    {
        var candidates = CollectCandidates(
            explicitPath,
            searchDirs,
            ["python.exe", "python3.exe", "python", "python3"],
            GetExtraPythonPaths(),
            skipWindowsAppsStubs: false);

        var sawStub = false;
        var lastError = string.Empty;

        foreach (var candidate in candidates)
        {
            if (IsWindowsAppsStubPath(candidate))
            {
                sawStub = true;
                continue;
            }

            if (!validateVersions)
            {
                return new ToolProbeResult("python", ToolStatus.Available, candidate, null, $"Found '{candidate}'.");
            }

            var (ok, output, exitCode) = RunVersionCommand(candidate, "--version");
            if (ok && !LooksLikeStoreStubOutput(output) && PythonVersionRegex().IsMatch(output))
            {
                var version = ExtractFirstLine(output);
                return new ToolProbeResult("python", ToolStatus.Available, candidate, version, $"Validated '{candidate}' ({version}).");
            }

            if (LooksLikeStoreStubOutput(output))
            {
                sawStub = true;
                continue;
            }

            lastError = string.IsNullOrWhiteSpace(output)
                ? $"exit code {exitCode}"
                : ExtractFirstLine(output);
        }

        if (sawStub && string.IsNullOrWhiteSpace(lastError))
        {
            return new ToolProbeResult(
                "python",
                ToolStatus.InvalidStub,
                null,
                null,
                "Only Microsoft Store WindowsApps python stub was found; real Python installation is missing.");
        }

        return new ToolProbeResult(
            "python",
            string.IsNullOrWhiteSpace(lastError) ? ToolStatus.Missing : ToolStatus.Error,
            null,
            null,
            string.IsNullOrWhiteSpace(lastError)
                ? "Python executable not found on PATH or standard install locations."
                : $"Python candidate validation failed ({lastError}).");
    }

    private static ToolProbeResult ProbeStandardCliTool(
        string name,
        IReadOnlyList<string> executableNames,
        IReadOnlyList<string> extraPaths,
        string versionArgs,
        IReadOnlyList<string> searchDirs,
        bool validateVersions,
        string? explicitPath,
        string? workingDirectory = null)
    {
        var candidates = CollectCandidates(explicitPath, searchDirs, executableNames, extraPaths, skipWindowsAppsStubs: true);
        if (candidates.Count == 0)
        {
            return new ToolProbeResult(name, ToolStatus.Missing, null, null, $"{name} executable not found.");
        }

        var lastError = string.Empty;
        foreach (var candidate in candidates)
        {
            if (!validateVersions)
            {
                return new ToolProbeResult(name, ToolStatus.Available, candidate, null, $"Found '{candidate}'.");
            }

            var (ok, output, exitCode) = RunVersionCommand(candidate, versionArgs, workingDirectory);
            if (ok && !string.IsNullOrWhiteSpace(output))
            {
                var version = ExtractFirstLine(output);
                return new ToolProbeResult(name, ToolStatus.Available, candidate, version, $"Validated '{candidate}' ({version}).");
            }

            lastError = string.IsNullOrWhiteSpace(output) ? $"exit code {exitCode}" : ExtractFirstLine(output);
        }

        return new ToolProbeResult(name, ToolStatus.Error, null, null, $"{name} found but failed '{versionArgs}': {lastError}");
    }

    private static (ToolProbeResult Result, string? VcvarsPath, string? ClExePath) ProbeMsvc(
        IReadOnlyList<string> searchDirs,
        bool validateVersions,
        string? explicitVcvars,
        string? explicitCl,
        string? explicitVsWhere)
    {
        if (!OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(explicitVcvars) && string.IsNullOrWhiteSpace(explicitCl))
        {
            return (new ToolProbeResult("msvc", ToolStatus.Missing, null, null, "MSVC toolchain is Windows-only."), null, null);
        }

        string? vcvarsPath = !string.IsNullOrWhiteSpace(explicitVcvars) && File.Exists(explicitVcvars)
            ? Path.GetFullPath(explicitVcvars)
            : null;
        string? clExePath = !string.IsNullOrWhiteSpace(explicitCl) && File.Exists(explicitCl)
            ? Path.GetFullPath(explicitCl)
            : null;

        var installRoots = new List<string>();
        var vsWhere = ResolveVsWherePath(explicitVsWhere);
        if (!string.IsNullOrWhiteSpace(vsWhere))
        {
            foreach (var args in new[]
            {
                "-latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath",
                "-latest -products * -property installationPath"
            })
            {
                var (ok, output, _) = RunVersionCommand(vsWhere, args);
                if (ok && !string.IsNullOrWhiteSpace(output))
                {
                    foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (Directory.Exists(line) && !installRoots.Contains(line, StringComparer.OrdinalIgnoreCase))
                        {
                            installRoots.Add(line);
                        }
                    }
                }
            }
        }

        foreach (var fallbackRoot in GetFallbackVisualStudioRoots())
        {
            if (Directory.Exists(fallbackRoot) && !installRoots.Contains(fallbackRoot, StringComparer.OrdinalIgnoreCase))
            {
                installRoots.Add(fallbackRoot);
            }
        }

        foreach (var root in installRoots)
        {
            if (vcvarsPath is null)
            {
                var candidateVcvars = Path.Combine(root, "VC", "Auxiliary", "Build", "vcvars64.bat");
                if (File.Exists(candidateVcvars))
                {
                    vcvarsPath = candidateVcvars;
                }
            }

            if (clExePath is null)
            {
                var toolsMsvcDir = Path.Combine(root, "VC", "Tools", "MSVC");
                if (Directory.Exists(toolsMsvcDir))
                {
                    var versions = Directory.GetDirectories(toolsMsvcDir)
                        .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
                    foreach (var versionDir in versions)
                    {
                        var candidateCl = Path.Combine(versionDir, "bin", "Hostx64", "x64", "cl.exe");
                        if (!File.Exists(candidateCl))
                        {
                            candidateCl = Path.Combine(versionDir, "bin", "Hostx86", "x64", "cl.exe");
                        }

                        if (File.Exists(candidateCl))
                        {
                            clExePath = candidateCl;
                            break;
                        }
                    }
                }
            }
        }

        if (clExePath is null)
        {
            var pathCls = CollectCandidates(null, searchDirs, ["cl.exe"], [], skipWindowsAppsStubs: true);
            clExePath = pathCls.FirstOrDefault();
        }

        if (vcvarsPath is null && clExePath is null)
        {
            return (new ToolProbeResult("msvc", ToolStatus.Missing, null, null, "Visual Studio Build Tools / vcvars64.bat / cl.exe not found."), null, null);
        }

        string? version = null;
        if (validateVersions && clExePath is not null)
        {
            version = ReadFileProductVersion(clExePath);
            if (string.IsNullOrWhiteSpace(version))
            {
                var (_, output, _) = RunVersionCommand(clExePath, string.Empty);
                if (!string.IsNullOrWhiteSpace(output))
                {
                    version = ExtractFirstLine(output);
                }
            }
        }

        var primaryPath = vcvarsPath ?? clExePath;
        var diagParts = new List<string>();
        if (vcvarsPath is not null)
        {
            diagParts.Add($"vcvars64='{vcvarsPath}'");
        }

        if (clExePath is not null)
        {
            diagParts.Add($"cl='{clExePath}'");
        }

        if (!string.IsNullOrWhiteSpace(version))
        {
            diagParts.Add($"version={version}");
        }

        var result = new ToolProbeResult("msvc", ToolStatus.Available, primaryPath, version, string.Join("; ", diagParts));
        return (result, vcvarsPath, clExePath);
    }

    private static ToolProbeResult ProbeBrowser(
        IReadOnlyList<string> searchDirs,
        bool validateVersions,
        string? explicitPath)
    {
        var candidates = CollectCandidates(
            explicitPath,
            searchDirs,
            OperatingSystem.IsWindows()
                ? ["chrome.exe", "msedge.exe"]
                : ["google-chrome", "chromium", "chromium-browser", "microsoft-edge"],
            GetExtraBrowserPaths(),
            skipWindowsAppsStubs: true);

        if (candidates.Count == 0)
        {
            return new ToolProbeResult("browser", ToolStatus.Missing, null, null, "Neither Microsoft Edge nor Google Chrome was found.");
        }

        var selected = candidates[0];
        string? version = null;
        if (validateVersions)
        {
            if (OperatingSystem.IsWindows())
            {
                // Avoid launching GUI browser executables on Windows just to query version; FileVersionInfo is instant.
                version = ReadFileProductVersion(selected);
            }
            else
            {
                var (ok, output, _) = RunVersionCommand(selected, "--version");
                if (ok && !string.IsNullOrWhiteSpace(output))
                {
                    version = ExtractFirstLine(output);
                }
            }
        }

        var diagnostic = string.IsNullOrWhiteSpace(version)
            ? $"Found '{selected}'."
            : $"Found '{selected}' ({version}).";
        return new ToolProbeResult("browser", ToolStatus.Available, selected, version, diagnostic);
    }

    private static List<string> CollectCandidates(
        string? explicitPath,
        IReadOnlyList<string> searchDirs,
        IReadOnlyList<string> executableNames,
        IReadOnlyList<string> extraPaths,
        bool skipWindowsAppsStubs)
    {
        var results = new List<string>();
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);

        void TryAdd(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(path.Trim().Trim('"'));
                if (skipWindowsAppsStubs && IsWindowsAppsStubPath(full))
                {
                    return;
                }

                if (File.Exists(full) && seen.Add(full))
                {
                    results.Add(full);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                // Ignore malformed PATH entries.
            }
        }

        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            TryAdd(explicitPath);
            return results;
        }

        foreach (var dir in searchDirs)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            if (skipWindowsAppsStubs && IsWindowsAppsStubPath(dir))
            {
                continue;
            }

            foreach (var exe in executableNames)
            {
                TryAdd(Path.Combine(dir, exe));
            }
        }

        foreach (var extra in extraPaths)
        {
            TryAdd(extra);
        }

        return results;
    }

    private static IReadOnlyList<string> GetPathDirectories()
    {
        var raw = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        return raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static IReadOnlyList<string> GetExtraPythonPaths()
    {
        var list = new List<string>();
        if (!OperatingSystem.IsWindows())
        {
            list.AddRange(["/usr/bin/python3", "/usr/local/bin/python3", "/usr/bin/python"]);
            return list;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            list.Add(Path.Combine(programFiles, "PyManager", "python.exe"));
            AddGlobbedPython(Path.Combine(programFiles), list);
        }

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            AddGlobbedPython(Path.Combine(localAppData, "Programs", "Python"), list);
        }

        AddGlobbedPython("C:\\", list);
        return list;

        static void AddGlobbedPython(string parentDir, List<string> target)
        {
            try
            {
                if (!Directory.Exists(parentDir))
                {
                    return;
                }

                foreach (var dir in Directory.EnumerateDirectories(parentDir, "Python*")
                             .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    target.Add(Path.Combine(dir, "python.exe"));
                }
            }
            catch
            {
                // Best-effort discovery only.
            }
        }
    }

    private static IReadOnlyList<string> GetExtraNodePaths()
    {
        if (!OperatingSystem.IsWindows())
        {
            return ["/usr/local/bin/node", "/usr/bin/node"];
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return
        [
            Path.Combine(pf, "nodejs", "node.exe"),
            Path.Combine(pf86, "nodejs", "node.exe"),
            Path.Combine(local, "Programs", "nodejs", "node.exe")
        ];
    }

    private static IReadOnlyList<string> GetExtraDotNetPaths()
    {
        if (!OperatingSystem.IsWindows())
        {
            return ["/usr/share/dotnet/dotnet", "/usr/local/share/dotnet/dotnet", "/usr/bin/dotnet"];
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return [Path.Combine(pf, "dotnet", "dotnet.exe")];
    }

    private static IReadOnlyList<string> GetExtraRustcPaths()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            return [];
        }

        return OperatingSystem.IsWindows()
            ? [Path.Combine(home, ".cargo", "bin", "rustc.exe")]
            : [Path.Combine(home, ".cargo", "bin", "rustc")];
    }

    private static IReadOnlyList<string> GetExtraElanPaths(string binaryName)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            return [];
        }

        return OperatingSystem.IsWindows()
            ? [Path.Combine(home, ".elan", "bin", binaryName + ".exe")]
            : [Path.Combine(home, ".elan", "bin", binaryName)];
    }

    private static IReadOnlyList<string> GetExtraBrowserPaths()
    {
        if (!OperatingSystem.IsWindows())
        {
            return ["/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/microsoft-edge"];
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return
        [
            Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(local, "Microsoft", "Edge", "Application", "msedge.exe")
        ];
    }

    private static string? ResolveVsWherePath(string? explicitVsWhere)
    {
        if (!string.IsNullOrWhiteSpace(explicitVsWhere))
        {
            return File.Exists(explicitVsWhere) ? Path.GetFullPath(explicitVsWhere) : null;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var root in new[] { pf86, pf })
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var candidate = Path.Combine(root, "Microsoft Visual Studio", "Installer", "vswhere.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> GetFallbackVisualStudioRoots()
    {
        if (!OperatingSystem.IsWindows())
        {
            yield break;
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var editions = new[] { "Enterprise", "Professional", "Community", "BuildTools" };
        var versions = new[] { "18", "2022", "2019" };
        foreach (var baseDir in new[] { pf, pf86 })
        {
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                continue;
            }

            foreach (var ver in versions)
            {
                foreach (var edition in editions)
                {
                    yield return Path.Combine(baseDir, "Microsoft Visual Studio", ver, edition);
                }
            }
        }
    }

    private static string? ResolveLeanVerificationDirectory()
    {
        var candidates = new List<string?>
        {
            Path.Combine(Directory.GetCurrentDirectory(), "verification"),
            Path.Combine(AppContext.BaseDirectory, "verification")
        };

        try
        {
            var resolved = BenchmarkPathResolver.Resolve();
            if (!string.IsNullOrWhiteSpace(resolved.AssetRoot))
            {
                candidates.Add(Path.Combine(resolved.AssetRoot, "verification"));
            }
        }
        catch
        {
            // Best-effort asset root lookup only.
        }

        foreach (var dir in candidates)
        {
            if (!string.IsNullOrWhiteSpace(dir)
                && Directory.Exists(dir)
                && File.Exists(Path.Combine(dir, "lean-toolchain")))
            {
                return Path.GetFullPath(dir);
            }
        }

        return null;
    }

    private static (bool Success, string Output, int ExitCode) RunVersionCommand(
        string executablePath,
        string arguments,
        string? workingDirectory = null)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
            {
                startInfo.WorkingDirectory = workingDirectory;
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (false, "process failed to start", -1);
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit((int)DefaultCommandTimeout.TotalMilliseconds))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Best effort cleanup.
                }

                return (false, "timed out", -1);
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            var combined = string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
            return (process.ExitCode == 0, combined.Trim(), process.ExitCode);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, -1);
        }
    }

    private static string? ReadFileProductVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.ProductVersion))
            {
                return info.ProductVersion.Trim();
            }

            return string.IsNullOrWhiteSpace(info.FileVersion) ? null : info.FileVersion.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static bool LooksLikeStoreStubOutput(string output)
        => output.Contains("Microsoft Store", StringComparison.OrdinalIgnoreCase)
           || output.Contains("was not found; run without arguments", StringComparison.OrdinalIgnoreCase);

    private static string ExtractFirstLine(string text)
        => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;

    [GeneratedRegex(@"Python\s+\d+\.\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PythonVersionRegex();
}

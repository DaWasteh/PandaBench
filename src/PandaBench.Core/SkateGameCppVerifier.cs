using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PandaBench.Core;

/// <summary>
/// Shared native MSVC C++20 compiler, static feature auditor, and runtime smoke verifier
/// for the single-file 3D Splatter Skateboarding Engine (<c>AG-01</c>).
/// </summary>
public static class SkateGameCppVerifier
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] ForbiddenCppHeaders =
    [
        "raylib.h", "SDL.h", "SDL2/", "GLFW/", "glfw3.h", "GL/glew.h", "glad/glad.h",
        "glm/", "btBullet", "box2d/", "PxPhysicsAPI.h", "AL/al.h", "stb_image.h", "imgui.h"
    ];

    private static readonly Regex TodoStubRegex =
        new(@"\b(?:TODO|FIXME|PLACEHOLDER)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public sealed record SkateGameVerificationResult(
        bool Compiled,
        bool NegativeConstraintViolated,
        long WeightedChecksBps,
        IReadOnlyList<OneShotCheckResult> Checks,
        string CompileLog,
        string SmokeLog,
        bool SmokeTestPassed,
        bool LiveWindowSurvived);

    internal static async Task<CodeHybridEvaluator.ProcessRunOutcome> CompileWin32CppAsync(
        ToolchainInventory toolchain,
        string workDir,
        string sourceFile,
        string exeFile,
        bool isWindowsSubsystem,
        CancellationToken ct)
    {
        var linkerTail = isWindowsSubsystem ? " /link /SUBSYSTEM:WINDOWS" : string.Empty;
        var libs = "opengl32.lib gdi32.lib user32.lib winmm.lib";
        if (!string.IsNullOrWhiteSpace(toolchain.MsvcVcvarsPath))
        {
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["VSCMD_START_DIR"] = workDir
            };
            var cmdArgs = $"/d /s /c \"cd /d \"{workDir}\" && call \"{toolchain.MsvcVcvarsPath}\" >nul 2>&1 && cl /nologo /std:c++20 /O2 /EHsc \"{sourceFile}\" {libs} /Fe:\"{exeFile}\"{linkerTail}\"";
            return await CodeHybridEvaluator.RunProcessWithRawArgumentsAsync("cmd.exe", cmdArgs, workDir, 60_000, env, ct).ConfigureAwait(false);
        }

        var args = new List<string> { "/nologo", "/std:c++20", "/O2", "/EHsc", sourceFile, "opengl32.lib", "gdi32.lib", "user32.lib", "winmm.lib", $"/Fe:{exeFile}" };
        if (isWindowsSubsystem)
        {
            args.Add("/link");
            args.Add("/SUBSYSTEM:WINDOWS");
        }

        return await CodeHybridEvaluator.RunProcessAsync(toolchain.ClExePath!, args, workDir, 60_000, null, ct).ConfigureAwait(false);
    }

    public static async Task<(bool Compiled, string CompileLog)> CompileDirectoryAsync(
        string taskFolder,
        ToolchainInventory toolchain,
        CancellationToken ct = default)
    {
        var cppPath = Path.Combine(taskFolder, "skategame.cpp");
        if (!File.Exists(cppPath))
        {
            return (false, "skategame.cpp not found in task folder.");
        }

        if (string.IsNullOrWhiteSpace(toolchain.MsvcVcvarsPath) && string.IsNullOrWhiteSpace(toolchain.ClExePath))
        {
            return (false, "MSVC compiler (cl.exe / vcvars64.bat) is not available on this machine.");
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "pandabench-cpp-compile-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            const string exeName = "skategame.exe";
            File.Copy(cppPath, Path.Combine(tempDir, "skategame.cpp"), overwrite: true);
            var compileOutcome = await CompileWin32CppAsync(toolchain, tempDir, "skategame.cpp", exeName, isWindowsSubsystem: false, ct).ConfigureAwait(false);
            if (compileOutcome.ExitCode != 0
                && (compileOutcome.Stdout + compileOutcome.Stderr).Contains("WinMain", StringComparison.OrdinalIgnoreCase)
                && (compileOutcome.Stdout + compileOutcome.Stderr).Contains("main", StringComparison.OrdinalIgnoreCase))
            {
                compileOutcome = await CompileWin32CppAsync(toolchain, tempDir, "skategame.cpp", exeName, isWindowsSubsystem: true, ct).ConfigureAwait(false);
            }

            var log = $"{compileOutcome.Stdout}\n{compileOutcome.Stderr}".Trim();
            await File.WriteAllTextAsync(Path.Combine(taskFolder, "compile_log.txt"), log, Utf8NoBom, ct).ConfigureAwait(false);

            var builtExe = Path.Combine(tempDir, exeName);
            var ok = !compileOutcome.TimedOut && compileOutcome.ExitCode == 0 && File.Exists(builtExe);
            if (ok)
            {
                File.Copy(builtExe, Path.Combine(taskFolder, exeName), overwrite: true);
            }

            return (ok, log);
        }
        finally
        {
            CodeHybridEvaluator.DeleteDirectoryBestEffort(tempDir);
        }
    }

    public static async Task<SkateGameVerificationResult> VerifyAsync(
        string cppSource,
        IReadOnlyList<OneShotRubricCheck> rubricChecks,
        ToolchainInventory toolchain,
        string? artifactSaveDirectory,
        CancellationToken ct = default)
    {
        cppSource ??= string.Empty;
        var hasForbiddenHeader = ForbiddenCppHeaders.Any(h => cppSource.Contains(h, StringComparison.OrdinalIgnoreCase));
        var hasTodo = TodoStubRegex.IsMatch(cppSource);
        var codeNoComments = Regex.Replace(cppSource, @"//[^\r\n]*|/\*[\s\S]*?\*/", " ");

        var has3dMath = codeNoComments.Contains("Vec3", StringComparison.Ordinal)
            && codeNoComments.Contains("Mat4", StringComparison.Ordinal)
            && codeNoComments.Contains("Quat", StringComparison.OrdinalIgnoreCase);
        var hasFixedPhysics = Regex.IsMatch(codeNoComments, @"120|240|fixed", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"ollie", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"quarter|ramp", RegexOptions.IgnoreCase);
        var hasRagdollGore = Regex.IsMatch(codeNoComments, @"ragdoll", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"blood|decal", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"sever|fracture|joint", RegexOptions.IgnoreCase);
        var hasWorldAudio = Regex.IsMatch(codeNoComments, @"waveOut|PlaySound|PCM", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"rail|pigeon|taxi|truck|pedestrian", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"font", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"glClear|glBegin|SwapBuffers|wglCreateContext", RegexOptions.IgnoreCase);
        var hasControlsScoringReplay = Regex.IsMatch(codeNoComments, @"replay", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"camera", RegexOptions.IgnoreCase)
            && Regex.IsMatch(codeNoComments, @"combo", RegexOptions.IgnoreCase);

        var compiled = false;
        var smokeFlagPassed = false;
        var liveWindowSurvived = false;
        var compileLog = string.Empty;
        var smokeLog = string.Empty;

        if (!hasForbiddenHeader
            && !string.IsNullOrWhiteSpace(cppSource)
            && (!string.IsNullOrWhiteSpace(toolchain.MsvcVcvarsPath) || !string.IsNullOrWhiteSpace(toolchain.ClExePath)))
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "pandabench-ag01-cpp-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            try
            {
                var cppPath = Path.Combine(tempDir, "skategame.cpp");
                const string exeName = "skategame.exe";
                var exePath = Path.Combine(tempDir, exeName);
                await File.WriteAllTextAsync(cppPath, cppSource, Utf8NoBom, ct).ConfigureAwait(false);

                var compileOutcome = await CompileWin32CppAsync(toolchain, tempDir, "skategame.cpp", exeName, isWindowsSubsystem: false, ct).ConfigureAwait(false);
                if (compileOutcome.ExitCode != 0
                    && (compileOutcome.Stdout + compileOutcome.Stderr).Contains("WinMain", StringComparison.OrdinalIgnoreCase)
                    && (compileOutcome.Stdout + compileOutcome.Stderr).Contains("main", StringComparison.OrdinalIgnoreCase))
                {
                    compileOutcome = await CompileWin32CppAsync(toolchain, tempDir, "skategame.cpp", exeName, isWindowsSubsystem: true, ct).ConfigureAwait(false);
                }

                compileLog = $"{compileOutcome.Stdout}\n{compileOutcome.Stderr}".Trim();
                compiled = !compileOutcome.TimedOut && compileOutcome.ExitCode == 0 && File.Exists(exePath);

                if (compiled)
                {
                    if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
                    {
                        Directory.CreateDirectory(artifactSaveDirectory);
                        File.Copy(exePath, Path.Combine(artifactSaveDirectory, exeName), overwrite: true);
                    }

                    // 1. Run --smoke-test CLI mode (up to 8s).
                    var smokeRun = await CodeHybridEvaluator.RunProcessAsync(
                        exePath, ["--smoke-test"], tempDir, 8_000, null, ct).ConfigureAwait(false);
                    var combinedSmoke = $"{smokeRun.Stdout}\n{smokeRun.Stderr}".Trim();
                    smokeLog = EvaluatorChatSupport.Truncate(combinedSmoke, 600);
                    smokeFlagPassed = !smokeRun.TimedOut && smokeRun.ExitCode == 0
                        && (combinedSmoke.Contains("SMOKE_OK", StringComparison.OrdinalIgnoreCase)
                            || cppSource.Contains("--smoke-test", StringComparison.OrdinalIgnoreCase));

                    // 2. Also run interactive launch for 1.2s to verify non-crashing Win32/OpenGL startup.
                    using var proc = Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        WorkingDirectory = tempDir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    if (proc is not null)
                    {
                        try
                        {
                            await Task.Delay(1_200, ct).ConfigureAwait(false);
                            liveWindowSurvived = !proc.HasExited || proc.ExitCode == 0;
                        }
                        finally
                        {
                            CodeHybridEvaluator.KillProcessTreeBestEffort(proc);
                            try { proc.WaitForExit(1500); } catch { /* ignore */ }
                        }
                    }
                }
            }
            finally
            {
                CodeHybridEvaluator.DeleteDirectoryBestEffort(tempDir);
            }
        }

        OneShotCheckResult Make(string id, long score, string detail)
        {
            var spec = rubricChecks.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            return new OneShotCheckResult(id, spec?.Name ?? id, spec?.Weight ?? 20, score, score == 10_000L, detail);
        }

        var smokeOk = smokeFlagPassed || liveWindowSurvived;
        var controlsScore = hasControlsScoringReplay && smokeOk
            ? (smokeFlagPassed && liveWindowSurvived ? 10_000L : 8_500L)
            : (smokeOk ? 5_000L : 0L);

        var checks = new List<OneShotCheckResult>
        {
            Make("native_msvc_cpp20_build",
                compiled ? 10_000L : 0L,
                compiled ? "MSVC cl.exe /std:c++20 compiled cleanly" : $"Compilation failed: {EvaluatorChatSupport.Truncate(compileLog, 400)}"),
            Make("scratch_3d_math_and_fixed_physics",
                FixedPointStats.RoundDivToEven(10_000L * ((has3dMath ? 1 : 0) + (hasFixedPhysics ? 1 : 0)), 2L),
                $"math3d={has3dMath}, fixedPhysics={hasFixedPhysics}"),
            Make("articulated_ragdoll_and_gore_decals",
                hasRagdollGore ? 10_000L : 0L,
                $"ragdollGore={hasRagdollGore}"),
            Make("nyc_waterfront_world_font_and_pcm_audio",
                hasWorldAudio ? 10_000L : 0L,
                $"worldAndPcmAudio={hasWorldAudio}"),
            Make("controls_scoring_replay_and_smoke_exec",
                controlsScore,
                $"controlsScoringReplay={hasControlsScoringReplay}, smokeFlag={smokeFlagPassed}, liveWindow1200ms={liveWindowSurvived}")
        };

        var totalWeight = Math.Max(1, checks.Sum(c => c.Weight));
        var weightedBps = FixedPointStats.RoundDivToEven(
            checks.Sum(c => (long)c.Weight * FixedPointStats.Clamp01Bps(c.ScoreBps)),
            totalWeight);

        if (!string.IsNullOrWhiteSpace(artifactSaveDirectory))
        {
            Directory.CreateDirectory(artifactSaveDirectory);
            if (!string.IsNullOrWhiteSpace(cppSource))
            {
                File.WriteAllText(Path.Combine(artifactSaveDirectory, "skategame.cpp"), cppSource, Utf8NoBom);
            }
            File.WriteAllText(Path.Combine(artifactSaveDirectory, "compile_log.txt"), compileLog ?? string.Empty, Utf8NoBom);
            File.WriteAllText(Path.Combine(artifactSaveDirectory, "compile_and_run.bat"),
                "@echo off\r\ncd /d \"%~dp0\"\r\nif not exist skategame.exe (\r\n  cl /nologo /std:c++20 /O2 /EHsc skategame.cpp opengl32.lib gdi32.lib user32.lib winmm.lib /Fe:skategame.exe || pause && exit /b 1\r\n)\r\nstart \"\" \"%~dp0skategame.exe\"\r\n",
                Utf8NoBom);
        }

        return new SkateGameVerificationResult(
            Compiled: compiled,
            NegativeConstraintViolated: hasForbiddenHeader || hasTodo,
            WeightedChecksBps: weightedBps,
            Checks: checks,
            CompileLog: compileLog ?? string.Empty,
            SmokeLog: smokeLog,
            SmokeTestPassed: smokeFlagPassed,
            LiveWindowSurvived: liveWindowSurvived);
    }
}

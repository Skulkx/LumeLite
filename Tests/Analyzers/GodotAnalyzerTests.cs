using LumeLite.Core.Metrics;
using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class GodotAnalyzerTests
{
    private const string Banner = "Godot Engine v4.3.stable.official - https://godotengine.org\n";

    // ── Godot Script ────────────────────────────────────────────────────────

    [Fact]
    public void ScriptAnalyzerSeparatesParseRuntimeShaderAndWarnings()
    {
        const string log = Banner +
            "SCRIPT ERROR: Parse Error: Identifier \"foo\" not declared in the current scope.\n" +
            "          at: GDScript::reload (res://scripts/player.gd:3)\n" +
            "SCRIPT ERROR: Invalid call. Nonexistent function 'bar' in base 'Node'.\n" +
            "          at: _ready (res://scripts/main.gd:12)\n" +
            "SCRIPT ERROR: Invalid call. Nonexistent function 'bar' in base 'Node'.\n" +
            "          at: _ready (res://scripts/main.gd:12)\n" +
            "SHADER ERROR: Unknown identifier.\n" +
            "          at: shader (res://shaders/glow.gdshader:7)\n" +
            "SCRIPT WARNING: The local variable \"unused\" is declared but never used.\n" +
            "          at: GDScript::reload (res://scripts/util.gd:9)\n";

        var analyzer = new GodotScriptAnalyzer();
        var results = AnalyzerHarness.RunGodot(analyzer, log);

        var parse = Assert.Single(results, r => r.Title == "GDScript Parse Errors (1x)");
        Assert.Contains("res://scripts/player.gd:3", parse.Description);
        Assert.Equal(LogLevel.Error, parse.Severity);

        var runtime = Assert.Single(results, r => r.Title == "Runtime Script Errors (2x)");
        Assert.Contains("res://scripts/main.gd:12 (2x)", runtime.Description);
        Assert.Equal(LogLevel.Error, runtime.Severity);

        var shader = Assert.Single(results, r => r.Title == "Shader Errors (1x)");
        Assert.Contains("res://shaders/glow.gdshader:7", shader.Description);

        var warning = Assert.Single(results, r => r.Title == "Script Warnings (1x)");
        Assert.Contains("res://scripts/util.gd:9", warning.Description);
        Assert.Equal(LogLevel.Warning, warning.Severity);
    }

    [Fact]
    public void ScriptAnalyzerIgnoresNonGodotSources()
    {
        var analyzer = new GodotScriptAnalyzer();
        var results = AnalyzerHarness.Run(analyzer,
            "2026-01-01 10:00:00 ERROR SCRIPT ERROR: Parse Error: not Godot\n" +
            "2026-01-01 10:00:01 ERROR    at: f (res://a.gd:1)\n");
        Assert.Empty(results);
    }

    // ── Godot Runtime ───────────────────────────────────────────────────────

    [Fact]
    public void RuntimeAnalyzerReportsCrashLeakMissingResourceAndEngineDiagnostics()
    {
        const string log = Banner +
            "ERROR: Node not found: \"HUD/Coins\" (relative to \"/root/Main\").\n" +
            "   at: get_node (scene/main/node.cpp:1792)\n" +
            "WARNING: The local variable \"x\" is never used.\n" +
            "     at: reload (modules/gdscript/gdscript.cpp:10)\n" +
            "ERROR: Failed loading resource: res://scenes/missing.tscn. Make sure resources have been imported.\n" +
            "   at: load (core/io/resource_loader.cpp:1)\n" +
            "WARNING: ObjectDB instances leaked at exit (run with --verbose for details).\n" +
            "   at: cleanup (core/object/object.cpp:100)\n" +
            "================================================================\n" +
            "handle_crash: Program crashed with signal 11\n" +
            "Engine version: Godot Engine v4.3.stable.official\n" +
            "Dumping the backtrace. Please include this.\n" +
            "[1] /lib64/libc.so.6(+0x1a070) [0x7f00]\n" +
            "-- END OF C++ BACKTRACE --\n" +
            "================================================================\n" +
            "after crash\n";

        var analyzer = new GodotRuntimeAnalyzer();
        var results = AnalyzerHarness.RunGodot(analyzer, log);

        var crash = Assert.Single(results, r => r.Title == "Godot Crash (1x)");
        Assert.Equal(LogLevel.Critical, crash.Severity);
        Assert.Contains("line", crash.Description);

        var leaks = Assert.Single(results, r => r.Title == "Resource Leaks at Exit (1x)");
        Assert.Equal(LogLevel.Warning, leaks.Severity);

        var missing = Assert.Single(results, r => r.Title == "Missing Resources (1x)");
        Assert.Contains("res://scenes/missing.tscn", missing.Description);

        Assert.Contains(results, r => r.Title == "Engine Errors (1x)" && r.Description.Contains("scene/main/node.cpp:1792"));
        Assert.Contains(results, r => r.Title == "Engine Warnings (1x)");
    }

    [Fact]
    public void RuntimeAnalyzerRecognizesEveryLeakWording()
    {
        const string log = Banner +
            "ERROR: 2 RID allocations of type 'Texture' were leaked at exit.\n" +
            "   at: ~Utilities (drivers/gles3/storage/utilities.cpp:77)\n" +
            "WARNING: 2 RIDs of type \"Texture\" were leaked.\n" +
            "     at: finalize (drivers/vulkan/rendering_device_vulkan.cpp:9623)\n" +
            "ERROR: 2 resources still in use at exit.\n" +
            "   at: clear (core/io/resource.cpp:790)\n";

        var analyzer = new GodotRuntimeAnalyzer();
        var results = AnalyzerHarness.RunGodot(analyzer, log);

        var leaks = Assert.Single(results, r => r.Title == "Resource Leaks at Exit (3x)");
        Assert.Equal(LogLevel.Warning, leaks.Severity);
        // The leak records must not also be reported as generic engine errors.
        Assert.DoesNotContain(results, r => r.Title.StartsWith("Engine Errors"));
    }

    [Fact]
    public void RuntimeAnalyzerIgnoresNonGodotSources()
    {
        var analyzer = new GodotRuntimeAnalyzer();
        var results = AnalyzerHarness.Run(analyzer,
            "2026-01-01 10:00:00 ERROR Failed loading resource: res://x.tscn\n" +
            "2026-01-01 10:00:00 WARNING ObjectDB instances leaked at exit\n");
        Assert.Empty(results);
    }

    // ── Godot Performance ───────────────────────────────────────────────────

    private const string PerformanceLog = Banner +
        "Project FPS: 60 (16.67 mspf)\n" +
        "Project FPS: 25 (40.00 mspf)\n" +
        "Project FPS: 18 (55.56 mspf)\n" +
        "GPU PROFILE (total 38.0ms):\n" +
        "    -Render Opaque Pass: 24.0ms\n" +
        "    -Glow: 8.0ms\n" +
        "GPU PROFILE (total 30.0ms):\n" +
        "    -Render Opaque Pass: 18.0ms\n" +
        "    -Glow: 6.0ms\n" +
        "STARTUP BENCHMARK:\n" +
        "    - core : 0.100000 sec.\n" +
        "    - scene : 0.400000 sec.\n" +
        "    - total_time : 0.500000 sec.\n";

    [Fact]
    public void PerformanceAnalyzerReportsFpsGpuAndBenchmarkMetrics()
    {
        var analyzer = new GodotPerformanceAnalyzer();
        var results = AnalyzerHarness.RunGodot(analyzer, PerformanceLog);

        var fps = Assert.Single(results, r => r.Title.StartsWith("Low Frame Rate"));
        Assert.Equal("Low Frame Rate (2x below 30 FPS)", fps.Title);
        Assert.Equal(LogLevel.Critical, fps.Severity);
        Assert.Contains("average 34.3 FPS", fps.Description);
        Assert.Contains("minimum 18 FPS", fps.Description);
        Assert.Contains("55.56 ms", fps.Description);
        Assert.Contains("1 below 20 FPS", fps.Description);
        Assert.Equal(2, fps.RelatedEntryIds.Count);

        var gpu = Assert.Single(results, r => r.Title.StartsWith("High GPU Frame Time"));
        Assert.Equal(LogLevel.Warning, gpu.Severity);
        Assert.Contains("average 34.00 ms", gpu.Description);
        Assert.Contains("worst 38.00 ms", gpu.Description);
        Assert.Contains("Render Opaque Pass (21.00 ms avg, 24.00 ms peak)", gpu.Description);

        var benchmark = Assert.Single(results, r => r.Title == "Engine Benchmark (0.500 s)");
        Assert.Contains("Slowest phase: scene (0.400 s avg, 0.400 s max)", benchmark.Description);
        Assert.Equal(LogLevel.Info, benchmark.Severity);

        // Native Godot logs carry no timestamps, so there are findings but no time axis to plot on.
        Assert.Empty(analyzer.Curves);
    }

    [Fact]
    public void PerformanceAnalyzerBuildsCurvesFromTimestampedMetrics()
    {
        const string log = Banner +
            "2026-01-01T10:00:01Z Project FPS: 60 (16.67 mspf)\n" +
            "2026-01-01T10:00:02Z Project FPS: 30 (33.33 mspf)\n" +
            "2026-01-01T10:00:03Z GPU PROFILE (total 16.0ms):\n" +
            "2026-01-01T10:00:03Z     -Render Opaque Pass: 10.0ms\n" +
            "2026-01-01T10:00:03Z     -Glow: 3.0ms\n" +
            "2026-01-01T10:00:04Z GPU PROFILE (total 20.0ms):\n" +
            "2026-01-01T10:00:04Z     -Render Opaque Pass: 12.0ms\n" +
            "2026-01-01T10:00:04Z     -Glow: 4.0ms\n";

        var analyzer = new GodotPerformanceAnalyzer();
        var results = AnalyzerHarness.RunGodot(analyzer, log);

        var fps = Assert.Single(results, r => r.Title.StartsWith("Frame Rate"));
        Assert.Equal(LogLevel.Info, fps.Severity);
        Assert.Equal("Frame Rate (45.0 FPS avg)", fps.Title);

        var source = Assert.Single(analyzer.Curves);
        Assert.Equal(5, source.Series.Count);
        var fpsSeries = source.Series.Single(s => s.Name == "FPS");
        Assert.Equal(MetricUnit.Count, fpsSeries.Unit);
        Assert.Equal([60f, 30f], Enumerable.Range(0, fpsSeries.Count).Select(fpsSeries.ValueAt).ToArray());

        var gpuTotal = source.Series.Single(s => s.Name == "GPU Total");
        Assert.Equal(MetricUnit.Seconds, gpuTotal.Unit);
        Assert.Equal(0.016f, gpuTotal.ValueAt(0), 4);
        Assert.Equal(0.020f, gpuTotal.ValueAt(1), 4);

        var opaque = source.Series.Single(s => s.Name == "GPU Render Opaque Pass");
        Assert.Equal(0.010f, opaque.ValueAt(0), 4);
        Assert.Equal(0.012f, opaque.ValueAt(1), 4);
    }

    [Fact]
    public void PerformanceAnalyzerParsesNewBenchmarkFormatWithoutTotalLine()
    {
        const string log = Banner +
            "BENCHMARK:\n" +
            "\t[Startup]\n" +
            "\t\t- Main::Setup: 250.000 msec.\n" +
            "\t\t- SceneLoad: 1.500 sec.\n";

        var analyzer = new GodotPerformanceAnalyzer();
        var results = AnalyzerHarness.RunGodot(analyzer, log);

        var benchmark = Assert.Single(results, r => r.Title.StartsWith("Engine Benchmark"));
        Assert.Contains("1.750 s", benchmark.Title);
        Assert.Contains("Startup / SceneLoad", benchmark.Description);
        Assert.Contains("1.500 s", benchmark.Description);
    }

    [Fact]
    public void PerformanceAnalyzerIsSilentWithoutMetrics()
    {
        var analyzer = new GodotPerformanceAnalyzer();
        var results = AnalyzerHarness.RunGodot(analyzer, Banner + "hello\n");
        Assert.Empty(results);
        Assert.Empty(analyzer.Curves);
    }

    [Fact]
    public void PerformanceAnalyzerIgnoresNonGodotSources()
    {
        var analyzer = new GodotPerformanceAnalyzer();
        var results = AnalyzerHarness.Run(analyzer,
            "2026-01-01 10:00:00 Project FPS: 10 (100.00 mspf)\n" +
            "2026-01-01 10:00:01 GPU PROFILE (total 50.0ms):\n" +
            "2026-01-01 10:00:01     -Glow: 25.0ms\n");
        Assert.Empty(results);
        Assert.Empty(analyzer.Curves);
    }
}

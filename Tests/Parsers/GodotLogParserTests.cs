using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class GodotLogParserTests
{
    private readonly GodotLogParser _parser = new();

    private TestSink Run(string content, long blockOffset = 0, int firstLine = 1)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var sink = new TestSink(bytes);
        _parser.ParseBlock(bytes, blockOffset, firstLine, sink);
        return sink;
    }

    [Fact]
    public void DetectsGodotBannerAndErrorLogs()
    {
        Assert.True(_parser.CanParse(["Godot Engine v4.3.stable.official.77dcf97d8 - https://godotengine.org"]));
        Assert.True(_parser.CanParse(["Project FPS: 60 (16.67 mspf)"]));
        Assert.True(_parser.CanParse(["ERROR: boom", "   at: foo (scene/main/node.cpp:12)"]));
        Assert.True(_parser.TryDetect("Godot Engine v4.3.stable.official\nVulkan API 1.3\n"u8));
        Assert.False(_parser.CanParse(["2026-01-01 10:00:00 INFO ordinary log"]));
        Assert.False(_parser.CanParse(["ERROR: just an error without a location"]));
    }

    [Fact]
    public void ParsesBannerAndPlainOutputAsInfo()
    {
        var sink = Run("Godot Engine v4.3.stable.official - https://godotengine.org\n" +
                       "Hello from the game\n");

        Assert.Equal(2, sink.Records.Count);
        Assert.Equal(LogLevel.Info, sink.Level(0));
        Assert.Equal("Engine", sink.Category(0));
        Assert.Equal("Godot Engine v4.3.stable.official - https://godotengine.org", sink.Message(0));
        Assert.Equal(LogLevel.Info, sink.Level(1));
        Assert.Equal("Hello from the game", sink.Message(1));
        Assert.Equal(string.Empty, sink.Category(1));
    }

    [Fact]
    public void GroupsErrorWithItsAtLineAndExtractsSource()
    {
        var sink = Run("ERROR: Condition \"!is_inside_tree()\" is true.\n" +
                       "   at: get_global_transform (scene/3d/node_3d.cpp:343)\n" +
                       "next print\n");

        Assert.Equal(2, sink.Records.Count);
        Assert.Equal(LogLevel.Error, sink.Level(0));
        Assert.Equal("Engine", sink.Category(0));
        Assert.Equal("Condition \"!is_inside_tree()\" is true.", sink.Message(0));
        Assert.Equal("scene/3d/node_3d.cpp", sink.Source(0));
        Assert.Contains("at: get_global_transform", sink.Raw(0));
        Assert.Equal(1, sink.Records[0].LineNumber);
        Assert.Equal(3, sink.Records[1].LineNumber);
        Assert.Equal("next print", sink.Message(1));
    }

    [Fact]
    public void GroupsScriptErrorWithGDScriptBacktrace()
    {
        const string content =
            "SCRIPT ERROR: Invalid call. Nonexistent function 'foo' in base 'Node'.\n" +
            "          at: _ready (res://scripts/main.gd:12)\n" +
            "          GDScript backtrace (most recent call first):\n" +
            "              [0] _ready (res://scripts/main.gd:12)\n" +
            "WARNING: plain warning\n" +
            "     at: warn (core/object/object.cpp:1)\n";

        var sink = Run(content);
        Assert.Equal(2, sink.Records.Count);
        Assert.Equal(LogLevel.Error, sink.Level(0));
        Assert.Equal("Script", sink.Category(0));
        Assert.Equal("res://scripts/main.gd", sink.Source(0));
        Assert.Equal("Invalid call. Nonexistent function 'foo' in base 'Node'.", sink.Message(0));
        Assert.Contains("[0] _ready", sink.Raw(0));
        Assert.Equal(LogLevel.Warning, sink.Level(1));
        Assert.Equal("at: warn (core/object/object.cpp:1)", sink.Raw(1).Split('\n')[1].Trim());
    }

    [Theory]
    [InlineData("SCRIPT ERROR: Parse Error: Identifier \"foo\" not declared.\n          at: GDScript::reload (res://main.gd:3)\n", LogLevel.Error, "Script")]
    [InlineData("SHADER ERROR: Unknown identifier.\n          at: shader (res://shader.gdshader:7)\n", LogLevel.Error, "Shader")]
    [InlineData("USER ERROR: Save file version 7 is newer.\n   at: push_error (core/variant/variant_utility.cpp:1098)\n", LogLevel.Error, "User")]
    [InlineData("USER WARNING: Deprecated call.\n     at: push_warning (core/variant/variant_utility.cpp:1033)\n", LogLevel.Warning, "User")]
    [InlineData("USER SCRIPT ERROR: Invalid get index 'x'.\n          at: _ready (res://a.gd:2)\n", LogLevel.Error, "Script")]
    [InlineData("USER SCRIPT WARNING: Unused value.\n          at: _ready (res://a.gd:2)\n", LogLevel.Warning, "Script")]
    public void MapsEveryGodotSeverityPrefix(string line, LogLevel level, string category)
    {
        var sink = Run(line);
        Assert.Single(sink.Records);
        Assert.Equal(level, sink.Level(0));
        Assert.Equal(category, sink.Category(0));
    }

    [Fact]
    public void GroupsGpuProfileBlockIntoOneRecord()
    {
        const string content =
            "GPU PROFILE (total 13.846ms): \n" +
            "\t-Render Opaque Pass: 6.09354146321615ms\n" +
            "\t-Glow: 3.0395622253418ms\n" +
            "Project FPS: 36 (27.77 mspf)\n";

        var sink = Run(content);
        Assert.Equal(2, sink.Records.Count);
        Assert.Equal("GPU", sink.Category(0));
        Assert.Equal("GPU PROFILE (total 13.846ms):", sink.Message(0).Trim());
        Assert.Contains("-Glow", sink.Raw(0));
        Assert.Equal(LogLevel.Info, sink.Level(1));
    }

    [Fact]
    public void GroupsOldAndNewBenchmarkBlocks()
    {
        const string oldFormat =
            "STARTUP BENCHMARK:\n" +
            "\t- core :  0.027352  sec.\n" +
            "\t- total_time :  15.153595  sec.\n" +
            "after\n";
        var sink = Run(oldFormat);
        Assert.Equal(2, sink.Records.Count);
        Assert.Equal("Benchmark", sink.Category(0));
        Assert.Contains("total_time", sink.Raw(0));
        Assert.Equal("after", sink.Message(1));

        const string newFormat =
            "BENCHMARK:\n" +
            "\t[Startup]\n" +
            "\t\t- Main::Setup: 123.456 msec.\n" +
            "after\n";
        var sink2 = Run(newFormat);
        Assert.Equal(2, sink2.Records.Count);
        Assert.Equal("Benchmark", sink2.Category(0));
        Assert.Contains("Main::Setup", sink2.Raw(0));
    }

    [Fact]
    public void GroupsCrashBlockIntoCriticalRecord()
    {
        const string content =
            "================================================================\n" +
            "handle_crash: Program crashed with signal 4\n" +
            "Engine version: Godot Engine v4.5.stable.official\n" +
            "Dumping the backtrace. Please include this.\n" +
            "[1] /lib64/libc.so.6(+0x1a070) [0x7f00]\n" +
            "-- END OF C++ BACKTRACE --\n" +
            "================================================================\n" +
            "GDScript backtrace (most recent call first):\n" +
            "    [0] _ready (res://test.gd:5)\n" +
            "-- END OF GDSCRIPT BACKTRACE --\n" +
            "================================================================\n" +
            "next print\n";

        var sink = Run(content);
        Assert.Equal(2, sink.Records.Count);
        Assert.Equal(LogLevel.Critical, sink.Level(0));
        Assert.Equal("Crash", sink.Category(0));
        Assert.Equal("Program crashed with signal 4", sink.Message(0));
        Assert.Contains("_ready (res://test.gd:5)", sink.Raw(0));
        Assert.Equal("next print", sink.Message(1));
    }

    [Fact]
    public void AcceptsOptionalWrapperTimestampsAndConvertsToUtc()
    {
        const string content =
            "2026-01-01T10:00:00Z Godot Engine v4.3.stable.official\n" +
            "2026-01-01T10:00:01.250Z ERROR: boom\n" +
            "2026-01-01T10:00:01.250Z    at: f (res://a.gd:1)\n" +
            "[2026-01-01 10:00:02] next\n";

        var sink = Run(content);
        Assert.Equal(3, sink.Records.Count);
        Assert.Equal(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc).Ticks, sink.Records[0].TimestampUtcTicks);
        Assert.Equal(new DateTime(2026, 1, 1, 10, 0, 1, 250, DateTimeKind.Utc).Ticks, sink.Records[1].TimestampUtcTicks);
        Assert.Contains("at: f (res://a.gd:1)", sink.Raw(1));
        Assert.Equal(LogLevel.Error, sink.Level(1));
        Assert.Equal("res://a.gd", sink.Source(1));
        Assert.NotEqual(LogRecord.NoTimestamp, sink.Records[2].TimestampUtcTicks);
        Assert.Equal("next", sink.Message(2));
    }

    [Fact]
    public void InvalidTimestampIsKeptAsPlainText()
    {
        var sink = Run("2026-99-99 10:00:00 ERROR: not a real date\n");
        Assert.Single(sink.Records);
        Assert.False(sink.Records[0].HasTimestamp);
        Assert.Equal("2026-99-99 10:00:00 ERROR: not a real date", sink.Message(0));
    }

    [Fact]
    public void HandlesCrLfEmptyLinesAndOffsets()
    {
        var sink = Run("\r\nERROR: first\r\n   at: f (a.cpp:1)\r\n\r\nsecond\r\n", firstLine: 42);
        Assert.Equal(2, sink.Records.Count);
        Assert.Equal(43, sink.Records[0].LineNumber);
        Assert.Equal(2, sink.Records[0].RawOffset);
        Assert.Equal("first", sink.Message(0));
        Assert.Equal(38, sink.Records[1].RawOffset);
        Assert.Equal(46, sink.Records[1].LineNumber);
        Assert.Equal("second", sink.Message(1));

        var offset = Run("ERROR: boom\n   at: f (a.cpp:1)\nnext\n", blockOffset: 5000, firstLine: 17);
        Assert.Equal(5000, offset.Records[0].RawOffset);
        Assert.Equal(5000 + 31, offset.Records[1].RawOffset);
        Assert.Equal(17, offset.Records[0].LineNumber);
        Assert.Equal(19, offset.Records[1].LineNumber);
    }

    [Fact]
    public void FindRecordBoundaryDoesNotSplitMultilineError()
    {
        const string content =
            "ERROR: boom\n" +
            "   at: f (res://a.gd:1)\n" +
            "next\n";
        var bytes = Encoding.UTF8.GetBytes(content);
        int errorHeader = 0;
        int atLine = content.IndexOf("   at:", StringComparison.Ordinal);
        int nextLine = content.IndexOf("next", StringComparison.Ordinal);

        Assert.Equal(nextLine, _parser.FindRecordBoundary(bytes, errorHeader + 1));
        Assert.Equal(nextLine, _parser.FindRecordBoundary(bytes, atLine));
        Assert.Equal(bytes.Length, _parser.FindRecordBoundary(bytes, nextLine));
    }

    [Fact]
    public void LegacyParseReturnsTheSameLogicalRecords()
    {
        string[] lines =
        [
            "Godot Engine v4.3.stable.official",
            "ERROR: boom",
            "   at: f (res://a.gd:1)",
            "print",
        ];
        var entries = _parser.Parse(lines, "godot.log").ToList();
        Assert.Equal(3, entries.Count);
        Assert.Equal(LogLevel.Error, entries[1].Level);
        Assert.Equal("boom", entries[1].Message);
        Assert.Contains("at: f", entries[1].RawLine);
        Assert.Equal("res://a.gd", entries[1].Source);
        Assert.Equal(2, entries[1].LineNumber);
    }

    [Fact]
    public void ParsingIsDeterministicAcrossRepeatedRuns()
    {
        const string content =
            "Godot Engine v4.3.stable.official\n" +
            "ERROR: boom\n" +
            "   at: f (res://a.gd:1)\n" +
            "Project FPS: 60 (16.67 mspf)\n";
        var a = Run(content);
        var b = Run(content);
        Assert.Equal(a.Records.Count, b.Records.Count);
        for (int i = 0; i < a.Records.Count; i++)
        {
            Assert.Equal(a.Records[i], b.Records[i]);
            Assert.Equal(a.Message(i), b.Message(i));
            Assert.Equal(a.Source(i), b.Source(i));
            Assert.Equal(a.Category(i), b.Category(i));
        }
    }
}

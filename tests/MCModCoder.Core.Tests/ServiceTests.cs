using MCModCoder.Core.Services;

namespace MCModCoder.Core.Tests;

public class ServiceTests
{
    private const string PlaceholderPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAFklEQVR4nGPYpGRCEmIY1TCqYfhqAADYvAgQtZH+hQAAAABJRU5ErkJggg==";

    // ---------- 日志分析 ----------

    [Fact]
    public void LogAnalyzer_ParsesStandardMinecraftLine()
    {
        var e = LogAnalyzer.ParseLine("[12:00:00] [Render thread/ERROR]: java.lang.NullPointerException: test");

        Assert.Equal("12:00:00", e.Time);
        Assert.Equal("Render thread", e.Thread);
        Assert.Equal("ERROR", e.Level);
        Assert.Equal("java.lang.NullPointerException: test", e.Message);
        Assert.True(e.IsError);
        Assert.False(e.IsWarn);
    }

    [Fact]
    public void LogAnalyzer_ParsesPlainLineWithExceptionAsError()
    {
        var e = LogAnalyzer.ParseLine("java.lang.IllegalStateException: boom");

        Assert.Equal("ERROR", e.Level);
        Assert.Contains("IllegalStateException", e.Message);
    }

    [Fact]
    public void LogAnalyzer_DetectsCrashAndNullPointer()
    {
        var entries = new[]
        {
            LogAnalyzer.ParseLine("[1] [main/INFO]: Starting"),
            LogAnalyzer.ParseLine("[2] [main/ERROR]: The game crashed whilst loading"),
            LogAnalyzer.ParseLine("[3] [main/ERROR]: java.lang.NullPointerException: event handler"),
        };

        var findings = LogAnalyzer.Analyze(entries);

        Assert.Contains(findings, f => f.Title.Contains("崩溃"));
        Assert.Contains(findings, f => f.Title.Contains("空指针"));
        Assert.Contains(findings, f => f.Title == "日志统计" && f.Detail.Contains("ERROR 2"));
    }

    [Fact]
    public void LogAnalyzer_EmptyInput_StillReturnsStatistics()
    {
        var findings = LogAnalyzer.Analyze(Array.Empty<LogEntry>());

        Assert.Single(findings);
        Assert.Equal("日志统计", findings[0].Title);
    }

    // ---------- 自动命名 ----------

    [Fact]
    public void AutoNaming_Sanitize_NormalizesSpacesAndCase()
    {
        Assert.Equal("ruby_pickaxe", AutoNaming.Sanitize("  Ruby Pickaxe  "));
        Assert.Equal("", AutoNaming.Sanitize("   "));
    }

    [Fact]
    public void AutoNaming_Hash6_IsStableAndDiffersByContent()
    {
        Assert.Equal(AutoNaming.Hash6("ruby"), AutoNaming.Hash6("ruby"));
        Assert.NotEqual(AutoNaming.Hash6("ruby"), AutoNaming.Hash6("sapphire"));
        Assert.Equal(6, AutoNaming.Hash6("ruby").Length);
    }

    [Fact]
    public void AutoNaming_EnsureUnique_AppendsSequence()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "ruby.png"), "x");
            File.WriteAllText(Path.Combine(dir, "ruby_2.png"), "x");

            Assert.Equal("ruby_3", AutoNaming.EnsureUnique(dir, "ruby", ".png"));
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }

    // ---------- 全局搜索 ----------

    [Fact]
    public void WorkspaceSearch_FindsAiModuleAndAliases()
    {
        var hits = WorkspaceSearch.Search(null, "AI", 10);

        Assert.Contains(hits, h => h.Module == "ai" && h.Kind == "模块");
    }

    [Fact]
    public void WorkspaceSearch_FindsRecipeModuleByChineseAlias()
    {
        var hits = WorkspaceSearch.Search(null, "合成", 10);

        Assert.Contains(hits, h => h.Module == "recipe");
    }

    // ---------- AI 输出审计 ----------

    [Fact]
    public void AiAudit_EmptyImage_IsError()
    {
        var report = AiOutputAudit.AuditImage(Array.Empty<byte>());

        Assert.True(report.HasErrors);
        Assert.Contains(report.Findings, f => f.Code == "img.empty");
    }

    [Fact]
    public void AiAudit_NonPngData_IsError()
    {
        var report = AiOutputAudit.AuditImage(System.Text.Encoding.UTF8.GetBytes("{\"error\":\"bad gateway\"}"));

        Assert.True(report.HasErrors);
        Assert.Contains(report.Findings, f => f.Code == "img.signature");
    }

    [Fact]
    public void AiAudit_ValidPng_HasNoErrorsAndCorrectDimensions()
    {
        var png = Convert.FromBase64String(PlaceholderPngBase64);

        var info = PngInspector.Inspect(png);
        var report = AiOutputAudit.AuditImage(png, expectedWidth: 16, expectedHeight: 16);

        Assert.NotNull(info);
        Assert.Equal(16, info!.Width);
        Assert.Equal(16, info.Height);
        Assert.False(report.HasErrors);
    }

    [Fact]
    public void AiAudit_PromptRules_EmptyLongAndPlaceholder()
    {
        Assert.Contains(AiOutputAudit.AuditPrompt("").Findings, f => f.Code == "prompt.empty");
        Assert.Contains(AiOutputAudit.AuditPrompt(new string('a', 4001)).Findings, f => f.Code == "prompt.long");
        Assert.Contains(AiOutputAudit.AuditPrompt("draw {{modid}} item").Findings, f => f.Code == "prompt.placeholder");
        Assert.False(AiOutputAudit.AuditPrompt("a ruby pickaxe, 16x16 pixel art").HasWarnings);
    }

    [Fact]
    public void AiAudit_CodeBrackets_DetectsImbalance()
    {
        var broken = AiOutputAudit.AuditCode("public class A { void f() { }");
        var valid = AiOutputAudit.AuditCode("public class A { void f() { } }");

        Assert.Contains(broken.Findings, f => f.Code == "code.balance");
        Assert.False(valid.HasWarnings);
    }

    [Fact]
    public void SnippetLibrary_HasBuiltinJavaSnippets()
    {
        Assert.NotEmpty(SnippetLibrary.Builtin);
        Assert.Contains(SnippetLibrary.Builtin, s => s.Name.Contains("Forge") && s.Language == "java");
    }
}

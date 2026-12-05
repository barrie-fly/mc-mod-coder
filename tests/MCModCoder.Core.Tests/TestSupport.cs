using MCModCoder.Core.Models;

namespace MCModCoder.Core.Tests;

/// <summary>测试用临时目录与项目构造辅助。</summary>
internal static class TestSupport
{
    public static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mcmodcoder-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void DeleteTempDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 临时目录清理失败不影响断言结果 */ }
    }

    public static McProject NewProject(string dir, string loader = "Forge", string mcVersion = "1.20.1") => new()
    {
        Name = "RubyMod",
        ModId = "rubymod",
        McVersion = mcVersion,
        ModLoader = loader,
        Package = "com.example.rubymod",
        ProjectDir = dir,
    };
}

using MCModCoder.Core.Models;
using MCModCoder.Core.Services;

namespace MCModCoder.Core.Tests;

public class TemplateAndVersionTests
{
    [Fact]
    public void McVersions_MatrixIsUniqueAndComplete()
    {
        var all = McVersions.Supported;

        Assert.NotEmpty(all);
        Assert.Equal(all.Length, all.Select(v => v.Version).Distinct().Count());
        Assert.All(all, v =>
        {
            Assert.False(string.IsNullOrWhiteSpace(v.Version));
            Assert.NotEmpty(v.Loaders);
            Assert.False(string.IsNullOrWhiteSpace(v.JavaVersion));
        });
    }

    [Fact]
    public void McVersions_LoadersAndJavaFollowVersionRules()
    {
        Assert.Contains("Fabric", McVersions.LoadersFor("1.20.6"));
        Assert.Contains("NeoForge", McVersions.LoadersFor("1.20.6"));
        Assert.DoesNotContain("Forge", McVersions.LoadersFor("1.20.6"));

        Assert.Equal("25", McVersions.Find("26.3")!.JavaVersion);
        Assert.True(McVersions.Find("26.1")!.IsCalendarVersion);
        Assert.False(McVersions.Find("1.20.1")!.IsCalendarVersion);
    }

    [Fact]
    public void McVersions_UnknownVersionFallsBackToForge()
    {
        Assert.Null(McVersions.Find("0.0.0"));
        Assert.Equal(new[] { "Forge" }, McVersions.LoadersFor("0.0.0"));
    }

    [Fact]
    public void TemplateGenerator_Forge_GeneratesBuildableScaffold()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(dir, "Forge", "1.20.1");

            var written = TemplateGenerator.Generate(project);

            Assert.Contains("build.gradle", written);
            Assert.Contains("src/main/resources/META-INF/mods.toml", written);
            Assert.True(File.Exists(Path.Combine(dir, "build.gradle")));
            Assert.True(File.Exists(Path.Combine(dir, "src", "main", "java", "com", "example", "rubymod", "RubyMod.java")));
            Assert.True(File.Exists(Path.Combine(dir, "src", "main", "resources", "META-INF", "mods.toml")));
            Assert.True(File.Exists(Path.Combine(dir, "src", "main", "resources", "pack.mcmeta")));
            Assert.True(File.Exists(project.ProjectFilePath));
            Assert.Contains("net.minecraftforge.gradle", File.ReadAllText(Path.Combine(dir, "build.gradle")));
            Assert.Contains("modId = \"rubymod\"", File.ReadAllText(Path.Combine(dir, "src", "main", "resources", "META-INF", "mods.toml")));
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }

    [Fact]
    public void TemplateGenerator_Fabric_WritesFabricModJson()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(dir, "Fabric", "1.20.1");

            TemplateGenerator.Generate(project);

            var build = File.ReadAllText(Path.Combine(dir, "build.gradle"));
            var meta = Path.Combine(dir, "src", "main", "resources", "fabric.mod.json");
            Assert.Contains("fabric-loom", build);
            Assert.True(File.Exists(meta));
            Assert.Contains("\"id\": \"rubymod\"", File.ReadAllText(meta));
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }

    [Fact]
    public void TemplateGenerator_NeoForge126_WritesNeoforgeModsToml()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(dir, "NeoForge", "1.20.6");

            TemplateGenerator.Generate(project);

            Assert.True(File.Exists(Path.Combine(dir, "src", "main", "resources", "META-INF", "neoforge.mods.toml")));
            Assert.Contains("net.neoforged.gradle.userdev", File.ReadAllText(Path.Combine(dir, "build.gradle")));
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }

    [Fact]
    public void TemplateGenerator_Forge112_WritesLegacyMcmodInfo()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(dir, "Forge", "1.12.2");

            TemplateGenerator.Generate(project);

            Assert.True(File.Exists(Path.Combine(dir, "src", "main", "resources", "mcmod.info")));
            Assert.True(File.Exists(Path.Combine(dir, "src", "main", "java", "com", "example", "rubymod", "RubyMod.java")));
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }

    [Fact]
    public void TemplateGenerator_Rift_WritesRiftProject()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(dir, "Rift", "1.12.2");

            TemplateGenerator.Generate(project);

            Assert.Contains("riftgradle", File.ReadAllText(Path.Combine(dir, "build.gradle")));
            Assert.True(File.Exists(Path.Combine(dir, "src", "main", "java", "com", "example", "rubymod", "RubyMod.java")));
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }

    [Fact]
    public void TemplateGenerator_SanitizesModIdAndMainClass()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(dir, "Forge", "1.20.1");
            project.Name = "Ruby Mod";
            project.ModId = "Ruby-Mod!";
            project.Package = "com.example.ruby_mod";

            TemplateGenerator.Generate(project);

            var build = File.ReadAllText(Path.Combine(dir, "build.gradle"));
            Assert.Contains("archivesName = 'ruby_mod'", build);
            Assert.True(File.Exists(Path.Combine(dir, "src", "main", "java", "com", "example", "ruby_mod", "Ruby_Mod.java")));
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }
}

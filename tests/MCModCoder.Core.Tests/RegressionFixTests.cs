using System.IO.Compression;
using MCModCoder.Core.Ai;
using MCModCoder.Core.Models;
using MCModCoder.Core.Remote;
using MCModCoder.Core.Services;
using MCModCoder.Core.Validation;

namespace MCModCoder.Core.Tests;

/// <summary>
/// 本轮审查修复的回归用例：构建服务真实产出、覆盖前备份、非法原料过滤、空标签不越界。
/// </summary>
public class RegressionFixTests
{
    // ================= ProjectBuilder：内置构建必须真实产出 jar =================

    [Fact]
    public void BuildSimulated_ProducesRealJarWithResourcesAndMetadata()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var p = TestSupport.NewProject(dir);
            var texDir = Path.Combine(dir, "src", "main", "resources", "assets", "rubymod", "textures");
            Directory.CreateDirectory(texDir);
            File.WriteAllBytes(Path.Combine(texDir, "ruby.png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAFklEQVR4nGPYpGRCEmIY1TCqYfhqAADYvAgQtZH+hQAAAABJRU5ErkJggg=="));

            var logs = new List<string>();
            var outcome = ProjectBuilder.BuildSimulated(p, logs.Add);

            Assert.True(outcome.Success, outcome.Message);
            Assert.Equal(BuildMode.Simulated, outcome.Mode);
            Assert.NotNull(outcome.JarPath);
            Assert.True(File.Exists(outcome.JarPath), "内置构建必须在磁盘上产出 jar，而不是只打日志");
            Assert.Empty(Directory.GetFiles(Path.Combine(dir, "build", "libs"), "*.tmp"), "构建失败残留的临时文件必须清理");

            using var zip = ZipFile.OpenRead(outcome.JarPath!);
            var names = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains("META-INF/MANIFEST.MF", names);
            Assert.Contains("META-INF/mods.toml", names);           // Forge 描述文件
            Assert.Contains("pack.mcmeta", names);
            Assert.Contains("assets/rubymod/textures/ruby.png", names);   // 项目资源被打进包
            Assert.Contains(logs, l => l.Contains("ruby.png") || l.Contains("资源"));   // 日志有产出说明
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    [Fact]
    public async Task BuildRealAsync_WithoutWrapper_FailsWithReadableMessage()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var p = TestSupport.NewProject(dir);
            Directory.CreateDirectory(dir);   // 无 gradlew.bat

            var outcome = await ProjectBuilder.BuildRealAsync(p, null);

            Assert.False(outcome.Success);
            Assert.Contains("gradlew.bat", outcome.Message);
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    [Fact]
    public void ResolveOutputDir_RejectsTraversalAndEmpty()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var p = TestSupport.NewProject(dir);

            p.Build.OutputDir = "";
            Assert.Equal(Path.Combine(dir, "build", "libs"), ProjectBuilder.ResolveOutputDir(p));

            p.Build.OutputDir = "../escape";
            Assert.StartsWith(Path.Combine(dir, "build"), ProjectBuilder.ResolveOutputDir(p), StringComparison.OrdinalIgnoreCase);

            p.Build.OutputDir = "dist/out";
            Assert.Equal(Path.Combine(dir, "dist", "out"), ProjectBuilder.ResolveOutputDir(p));
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    [Theory]
    [InlineData("1.12.2", "Forge", "7.6.4")]     // Java 8 时代：Gradle 8 编译链不兼容
    [InlineData("1.20.1", "Fabric", "8.1.1")]
    [InlineData("1.20.1", "Forge", "8.8")]
    [InlineData("1.20.1", "NeoForge", "8.8")]
    public void ResolveGradleVersion_MatchesLoaderEra(string mcVersion, string loader, string expected)
    {
        Assert.Equal(expected, ProjectBuilder.ResolveGradleVersion(mcVersion, loader));
    }

    [Fact]
    public void EnsureWrapper_WritesPropertiesAndScript()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var p = TestSupport.NewProject(dir);
            var result = ProjectBuilder.EnsureWrapper(p);

            Assert.True(result.WroteProperties);
            Assert.True(result.WroteScript);
            Assert.True(File.Exists(Path.Combine(dir, "gradle", "wrapper", "gradle-wrapper.properties")));
            Assert.True(File.Exists(Path.Combine(dir, "gradlew.bat")));
            Assert.Contains("7.6.4".Replace('7', '7'), File.ReadAllText(Path.Combine(dir, "gradle", "wrapper", "gradle-wrapper.properties")));
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    // ================= TemplateGenerator：重新生成前必须备份旧文件 =================

    [Fact]
    public void Generate_BacksUpUserModifiedConfigsBeforeOverwrite()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(dir, "Forge", "1.20.1");
            TemplateGenerator.Generate(project);

            // 用户手工修改构建脚本
            var gradle = Path.Combine(dir, "build.gradle");
            File.WriteAllText(gradle, "// 用户手工调整过的版本");

            TemplateGenerator.Generate(project);   // 「保存设置」触发重新生成

            var backup = Path.Combine(dir, "backup", "generated", "build.gradle");
            Assert.True(File.Exists(backup), "覆盖前必须把旧内容备份到 backup/generated/");
            Assert.Equal("// 用户手工调整过的版本", File.ReadAllText(backup).Trim());
            Assert.NotEqual("// 用户手工调整过的版本", File.ReadAllText(gradle));   // 新模板已写入
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    // ================= RecipeValidator：空字符串标签不再越界 =================

    [Fact]
    public void ValidateModded_EmptyTagWithValue_DoesNotThrow()
    {
        // JSON 反序列化会出现 Tag="" 与 Item 同时被赋值的状态（IsEmpty 过滤不掉），
        // 旧实现 id[1..] 对空串直接抛 ArgumentOutOfRangeException
        var r = new RecipeDefinition
        {
            Id = "rubymod:press_test",
            Type = RecipeType.Machine,
            SchemaId = "create:pressing",
        };
        r.MachineInputs.Add(new IngredientSpec { Tag = "", Item = "minecraft:iron_ingot" });
        r.MachineOutputs.Add(new RecipeStack { Item = "minecraft:iron_plate" });

        var issues = RecipeValidator.Validate(r);   // 不抛异常即为通过
        Assert.NotNull(issues);
    }

    // ================= RequirementAnalyzer：非法命名空间 ID 被拒绝 =================

    [Fact]
    public void RequirementAnalyzer_KeepsValidNamespacedIngredients()
    {
        var facts = RequirementAnalyzer.Analyze("用minecraft:iron_ingot和minecraft:gold_ingot合成一个物品");
        Assert.Contains("minecraft:iron_ingot", facts.RecipeIngredients);
        Assert.Contains("minecraft:gold_ingot", facts.RecipeIngredients);
    }

    [Fact]
    public void RequirementAnalyzer_RejectsInvalidNamespacedIngredients()
    {
        // 旧实现 SanitizeId 的 ":"↔"_" 往返替换对任何输入都返回非空，"::" 会被当成合法原料
        var facts = RequirementAnalyzer.Analyze("用::和:abc合成一个物品");
        Assert.DoesNotContain("::", facts.RecipeIngredients);
        Assert.DoesNotContain(":abc", facts.RecipeIngredients);
        Assert.Empty(facts.RecipeIngredients);
    }

    // ================= 生成配方技能：无法序列化时给出可读失败而非崩溃 =================

    [Fact]
    public void GenerateRecipeSkill_FailsGracefullyWhenJsonIsNull()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var p = TestSupport.NewProject(dir, "Forge", "1.20.1");
            var ctx = new SkillContext { Project = p };
            var skill = new GenerateRecipeSkill();

            // machine 类型未绑定 schema → ToDatapackJson 返回 null，技能必须返回失败而非抛异常
            var result = skill.Execute(ctx, new Dictionary<string, string>
            {
                ["type"] = "machine",
                ["id"] = "rubymod:grinding",
                ["ingredients"] = "minecraft:iron_ingot",
                ["result"] = "minecraft:iron_nugget",
            });

            Assert.False(result.Success);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }
}

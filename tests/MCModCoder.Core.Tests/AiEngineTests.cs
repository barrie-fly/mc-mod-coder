using MCModCoder.Core.Ai;

namespace MCModCoder.Core.Tests;

public class AiEngineTests
{
    [Fact]
    public void RequirementAnalyzer_ExtractsModNameVersionLoaderAndFeatures()
    {
        var facts = RequirementAnalyzer.Analyze(
            "帮我做一个红宝石模组，MC 1.20.1，Forge 加载器，添加红宝石镐和紫水晶方块，并生成配方");

        Assert.Equal("红宝石", facts.ModName);
        Assert.Equal("1.20.1", facts.McVersion);
        Assert.Equal("Forge", facts.Loader);
        Assert.Contains(facts.Features, f => f.Kind == "tool" && f.Display == "红宝石");
        Assert.Contains(facts.Features, f => f.Kind == "block" && f.Display.EndsWith("紫水晶"));
    }

    [Fact]
    public void SkillRegistry_RegistersAllBuiltinSkills()
    {
        var registry = new SkillRegistry();

        var count = AiSkills.RegisterAll(registry);

        Assert.Equal(13, count);
        Assert.Equal(13, registry.Count);
        Assert.NotNull(registry.Get("code.generate"));
        Assert.NotNull(registry.Get("project.scaffold"));
        Assert.NotEmpty(registry.Discover("代码"));
    }

    [Fact]
    public void SkillRegistry_MissingRequiredArgument_ReturnsFailure()
    {
        var registry = new SkillRegistry();
        AiSkills.RegisterAll(registry);

        var result = registry.Invoke("code.generate", new SkillContext());

        Assert.False(result.Success);
        Assert.Contains("id", result.Message);
    }

    [Fact]
    public void ReadFileSkill_RejectsPathTraversal()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var ctx = new SkillContext { Project = TestSupport.NewProject(dir) };

            var result = new ReadFileSkill().Execute(ctx, new Dictionary<string, string>
            {
                ["path"] = "../outside.txt",
            });

            Assert.False(result.Success);
            Assert.Contains("非法路径", result.Message);
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }

    [Fact]
    public void GenerateCodeSkill_WritesLoaderSpecificJavaFile()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(dir);
            var ctx = new SkillContext { Project = project };

            var result = new GenerateCodeSkill().Execute(ctx, new Dictionary<string, string>
            {
                ["id"] = "ruby_pickaxe",
                ["kind"] = "tool",
                ["name"] = "红宝石镐",
            });

            Assert.True(result.Success, result.Message);
            var rel = result.Outputs["path"];
            var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full));

            var code = File.ReadAllText(full);
            Assert.Contains("class RubyPickaxe", code);
            Assert.Contains("ruby_pickaxe", code);
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }

    [Fact]
    public void DevEngine_PlanWithoutProject_OnlyAnalyzesRequirement()
    {
        var engine = new AiDevEngine();

        var plan = engine.Plan("做一个红宝石模组", null);

        Assert.Single(plan.Tasks);
        Assert.Equal("plan.analyze", plan.Tasks[0].SkillName);
    }

    [Fact]
    public void DevEngine_RunWithoutProject_CompletesRequirementTask()
    {
        var engine = new AiDevEngine();

        var plan = engine.Run("做一个红宝石模组，添加红宝石镐", null);

        Assert.True(plan.AllDone);
        Assert.False(plan.AnyFailed);
        Assert.Contains(engine.Log, line => line.Contains("执行结束"));
    }

    [Fact]
    public void DevEngine_PlanWithProject_IncludesScaffoldBuildAndVerify()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var engine = new AiDevEngine();
            var project = TestSupport.NewProject(dir);

            var plan = engine.Plan("做一个红宝石模组，添加红宝石镐，并生成配方", project);

            Assert.Contains(plan.Tasks, t => t.SkillName == "project.scaffold");
            Assert.Contains(plan.Tasks, t => t.SkillName == "code.generate");
            Assert.Contains(plan.Tasks, t => t.SkillName == "build.project");
            Assert.Contains(plan.Tasks, t => t.SkillName == "pack.modpack");
            Assert.Contains(plan.Tasks, t => t.SkillName == "pack.verify");
        }
        finally
        {
            TestSupport.DeleteTempDir(dir);
        }
    }
}

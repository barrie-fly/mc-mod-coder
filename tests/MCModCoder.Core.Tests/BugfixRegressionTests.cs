using MCModCoder.Core.Ai;
using MCModCoder.Core.Models;
using MCModCoder.Core.Serialization;
using MCModCoder.Core.Services;
using MCModCoder.Core.Simulation;
using Xunit;

namespace MCModCoder.Core.Tests;

/// <summary>针对已确认缺陷的回归测试（防止修复被回退）。</summary>
public class BugfixRegressionTests
{
    [Fact]
    public void DungeonGenerate_ThreeNormalRooms_DoesNotThrow()
    {
        // RoomCount=4 → 1 入口 + 3 普通房；宝物占 1、刷怪占 2 后普通房为 0，
        // 旧实现此时对空序列调用 First() 抛 InvalidOperationException。
        for (int seed = 1; seed <= 30; seed++)
        {
            var g = new DungeonGraph
            {
                Rules = new DungeonGenRules
                {
                    RoomCount = 4,
                    MinRoomSize = 7,
                    MaxRoomSize = 7,
                    IncludeTreasure = true,
                    IncludeSpawner = true,
                    IncludeBoss = true,
                    Seed = seed,
                },
            };
            var ex = Record.Exception(g.Generate);
            Assert.Null(ex);
            Assert.True(g.Rooms.Count >= 2);
        }
    }

    [Fact]
    public void PredictNext_ShortCode_DoesNotThrow()
    {
        // 旧实现对不足 500 字符的文本执行 [^500..]，抛 ArgumentOutOfRangeException。
        Assert.Empty(DevAssistant.PredictNext("x"));
        Assert.NotNull(DevAssistant.PredictNext("public void onTick() {\n"));
    }

    [Fact]
    public void ResourcePackExporter_TextureReferenceHasNoTexturesPrefix()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var written = ResourcePackExporter.Generate(root, "rubymod", 15,
                new[] { ("item/ruby", new byte[] { 1, 2, 3 }) });

            var model = Path.Combine(root, "assets", "rubymod", "models", "item", "ruby.json");
            Assert.True(File.Exists(model));
            var json = File.ReadAllText(model);
            Assert.Contains("\"layer0\": \"rubymod:item/ruby\"", json);
            Assert.DoesNotContain("textures/", json);
            Assert.Equal(3, written.Count);   // pack.mcmeta + 纹理 + 模型
        }
        finally { TestSupport.DeleteTempDir(root); }
    }

    [Fact]
    public void ResourcePackExporter_RejectsTraversalAndIllegalNamespace()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var written = ResourcePackExporter.Generate(root, "../evil", 15,
                new[] { ("../secret", new byte[] { 1 }), ("C:/abs", new byte[] { 2 }) });

            Assert.Single(written);   // 仅 pack.mcmeta，越界/绝对路径纹理全部跳过
            Assert.False(File.Exists(Path.Combine(root, "..", "secret.png")));
            Assert.False(Directory.Exists(Path.Combine(root, "assets")));
        }
        finally { TestSupport.DeleteTempDir(root); }
    }

    [Fact]
    public void NeoForgeTemplate_UsesBuildNumberVersionRange()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var p = TestSupport.NewProject(root, "NeoForge", "1.21.1");
            TemplateGenerator.Generate(p);

            var toml = Path.Combine(root, "src", "main", "resources", "META-INF", "neoforge.mods.toml");
            Assert.True(File.Exists(toml));
            var text = File.ReadAllText(toml);
            Assert.Contains("versionRange = \"[21.1,)\"", text);
            Assert.DoesNotContain("versionRange = \"[1,)\"", text);
        }
        finally { TestSupport.DeleteTempDir(root); }
    }

    [Fact]
    public void ExportToDatapack_FolderNameFollowsPackFormat()
    {
        Assert.Equal("recipes", RecipeJsonSerializer.FolderName(15));
        Assert.Equal("recipes", RecipeJsonSerializer.FolderName(41));
        Assert.Equal("recipe", RecipeJsonSerializer.FolderName(48));
    }

    [Fact]
    public void Template_UsesSanitizedTextAndPackage()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var p = TestSupport.NewProject(root, "NeoForge", "1.21.1");
            p.Name = "Ruby Mod";
            p.Description = "say \"hi\"\nsecond line";
            p.Package = "com..9bad";
            TemplateGenerator.Generate(p);

            var toml = File.ReadAllText(Path.Combine(root, "src", "main", "resources", "META-INF", "neoforge.mods.toml"));
            // 引号/换行被净化：描述仍完整保留在同一行，且不再出现破坏 TOML 的原始引号
            Assert.Contains("say ’hi’ second line", toml);
            Assert.DoesNotContain("say \"hi\"", toml);

            var gradle = File.ReadAllText(Path.Combine(root, "build.gradle"));
            Assert.Contains("group = 'com._9bad'", gradle);
            Assert.DoesNotContain("com..9bad", gradle);
        }
        finally { TestSupport.DeleteTempDir(root); }

        Assert.Throws<System.IO.InvalidDataException>(() =>
        {
            var bad = TestSupport.NewProject(TestSupport.CreateTempDir(), "Forge", "1.20.1");
            bad.Name = "bad\"name";
            TemplateGenerator.Generate(bad);
        });
    }

    [Fact]
    public void AnimationSample_NullKeys_ReturnsNeutral()
    {
        var a = new AnimationConfig { Keys = null! };
        Assert.Equal(1, a.Sample(0.5));
    }

    [Fact]
    public void AutoNaming_TextureNameContainsBothDimensions()
    {
        var name = AutoNaming.ForTexture(16, 32, "abcd", "rubymod");
        Assert.Contains("16x32", name);
        Assert.StartsWith("rubymod_tex_", name);
    }

    [Fact]
    public void LogAnalyzer_SinglePassEnumerable_IsMaterializedOnce()
    {
        var entries = new OneShot(new[]
        {
            new LogEntry { Level = "ERROR", Message = "java.lang.NullPointerException: boom" },
            new LogEntry { Level = "WARN", Message = "deprecated" },
        });
        var findings = LogAnalyzer.Analyze(entries);
        Assert.NotNull(findings);
    }

    [Fact]
    public void GenerateRecipeSkill_WritesToVersionedFolder()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var p = TestSupport.NewProject(root, "NeoForge", "1.21.1");
            var ctx = new SkillContext { Project = p, Log = _ => { } };
            var result = new GenerateRecipeSkill().Execute(ctx, new Dictionary<string, string>
            {
                ["result"] = "ruby_block",
                ["type"] = "shapeless",
                ["ingredients"] = "minecraft:ruby",
            });
            Assert.True(result.Success, result.Message);
            Assert.True(File.Exists(Path.Combine(root, "src", "main", "resources", "data", "rubymod", "recipe", "ruby_block.json")));
        }
        finally { TestSupport.DeleteTempDir(root); }
    }

    [Fact]
    public void ExportToDatapack_SanitizesNamespaceDots()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var r = new RecipeDefinition
            {
                Id = "..:r",
                Type = RecipeType.CraftingShapeless,
                ShapelessIngredients = { IngredientSpec.Parse("minecraft:stick") },
                Result = new ResultSpec { Item = "minecraft:torch" },
            };
            RecipeJsonSerializer.ExportToDatapack(new[] { r }, root, "..", 15);
            Assert.True(File.Exists(Path.Combine(root, "data", "mymod", "recipes", "r.json")));
            Assert.False(File.Exists(Path.Combine(root, "..", "r.json")));
        }
        finally { TestSupport.DeleteTempDir(root); }
    }

    [Fact]
    public void FromJson_ParsesVanillaObjectIngredients()
    {
        // 原版数据包用 {"item": ...} / {"tag": ...} 对象描述配料；
        // 旧实现对 JsonObject 调用 GetValue<string>() 抛异常，整份配方被判为解析失败。
        const string json = """
        {
          "type": "minecraft:crafting_shaped",
          "pattern": ["XX", "##"],
          "key": {
            "X": { "item": "minecraft:iron_ingot" },
            "#": { "tag": "minecraft:planks" }
          },
          "result": { "id": "minecraft:iron_door", "count": 3 }
        }
        """;
        var r = RecipeJsonSerializer.FromJson("test:door", json);

        Assert.NotNull(r);
        Assert.Equal(RecipeType.CraftingShaped, r!.Type);
        Assert.Equal("minecraft:iron_ingot", r.Key["X"].Item);
        Assert.Equal("#minecraft:planks", r.Key["#"].Tag);
        Assert.Equal("minecraft:iron_door", r.Result.Item);
        Assert.Equal(3, r.Result.Count);
    }

    [Fact]
    public void FromJson_ParsesShapelessObjectIngredients()
    {
        const string json = """
        {
          "type": "minecraft:crafting_shapeless",
          "ingredients": [
            { "item": "minecraft:stick" },
            { "tag": "minecraft:planks" }
          ],
          "result": { "item": "minecraft:torch", "count": 4 }
        }
        """;
        var r = RecipeJsonSerializer.FromJson("test:torch", json);

        Assert.NotNull(r);
        Assert.Equal(2, r!.ShapelessIngredients.Count);
        Assert.Equal("minecraft:stick", r.ShapelessIngredients[0].Item);
        Assert.Equal("#minecraft:planks", r.ShapelessIngredients[1].Tag);
    }

    [Fact]
    public void RedstoneGrid_NewLeverStartsOff()
    {
        // 旧实现把新放置的拉杆初始化为开启，第一次点击反而关灯，
        // 与「点击开启」的交互直觉及内置测试套件相反。
        var g = new RedstoneGrid(7, 3);
        g.Place(0, 1, SimBlock.Lever);
        g.Place(1, 1, SimBlock.Wire);
        g.Place(2, 1, SimBlock.Wire);
        g.Place(3, 1, SimBlock.Lamp);

        g.Tick();
        Assert.False(g.OnState[3, 1]);   // 初始关闭 → 灯灭

        g.Interact(0, 1);                // 点击打开
        g.Tick();
        Assert.True(g.OnState[3, 1]);    // 灯亮

        g.Interact(0, 1);                // 再点击关闭
        g.Tick();
        Assert.False(g.OnState[3, 1]);
    }

    private sealed class OneShot : IEnumerable<LogEntry>
    {
        private readonly List<LogEntry> _items;
        private bool _used;
        public OneShot(IEnumerable<LogEntry> items) => _items = items.ToList();
        public IEnumerator<LogEntry> GetEnumerator()
        {
            if (_used) throw new InvalidOperationException("序列被重复枚举");
            _used = true;
            return _items.GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

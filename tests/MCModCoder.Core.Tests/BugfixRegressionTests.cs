using MCModCoder.Core.Ai;
using MCModCoder.Core.Models;
using MCModCoder.Core.Remote;
using MCModCoder.Core.Serialization;
using MCModCoder.Core.Services;
using MCModCoder.Core.Simulation;
using MCModCoder.Core.Validation;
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
            Assert.Equal(4, written.Count);   // pack.mcmeta + pack.png + 纹理 + 模型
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

            Assert.Equal(2, written.Count);   // pack.mcmeta + pack.png，越界/绝对路径纹理全部跳过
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

    [Fact]
    public void Redstone_RepeaterOnlyEmitsTowardFront()
    {
        var g = new RedstoneGrid(5, 3);
        g.Place(1, 1, SimBlock.Lever);
        g.Place(2, 1, SimBlock.RepeaterEast);
        g.Place(3, 1, SimBlock.Lamp);   // 中继器前方
        g.Place(2, 0, SimBlock.Lamp);   // 中继器侧面
        g.Interact(1, 1);
        g.Tick();

        Assert.True(g.OnState[3, 1]);
        Assert.False(g.OnState[2, 0]);   // 旧实现全向输出，侧面灯也会亮
    }

    [Fact]
    public void Redstone_TorchesDoNotPowerEachOther()
    {
        var g = new RedstoneGrid(2, 1);
        g.Place(0, 0, SimBlock.Torch);
        g.Place(1, 0, SimBlock.Torch);
        g.Tick();

        // 火把之间需要导线/中继器才能互相影响，直接相邻时都保持点亮
        Assert.True(g.OnState[0, 0]);
        Assert.True(g.OnState[1, 0]);
    }

    [Fact]
    public void Redstone_WiresDoNotCoupleDiagonally()
    {
        var g = new RedstoneGrid(4, 4);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 1, SimBlock.Wire);   // 与 (1,0) 斜对角
        g.Place(3, 2, SimBlock.Lamp);
        g.Interact(0, 0);
        g.Tick();

        Assert.Equal(0, g.Strength[2, 1]);
        Assert.False(g.OnState[3, 2]);
    }

    [Fact]
    public void Redstone_SolidBlockConductsPower()
    {
        var g = new RedstoneGrid(4, 1);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.SolidBlock);
        g.Place(2, 0, SimBlock.Wire);
        g.Place(3, 0, SimBlock.Lamp);
        g.Interact(0, 0);
        g.Tick();

        Assert.Equal(15, g.Strength[1, 0]);
        Assert.Equal(14, g.Strength[2, 0]);
        Assert.True(g.OnState[3, 0]);
    }

    [Fact]
    public void Redstone_TorchWithOwnWireStaysLit()
    {
        var g = new RedstoneGrid(2, 1);
        g.Place(0, 0, SimBlock.Torch);
        g.Place(1, 0, SimBlock.Wire);
        g.Tick();
        Assert.True(g.OnState[0, 0]);    // 自身输出不应把自己关掉
        Assert.Equal(14, g.Strength[1, 0]);

        g.Tick();
        Assert.True(g.OnState[0, 0]);
    }

    [Fact]
    public void Redstone_TorchInverterWorks()
    {
        var g = new RedstoneGrid(5, 1);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.Torch);
        g.Place(3, 0, SimBlock.Wire);
        g.Place(4, 0, SimBlock.Lamp);

        g.Tick();
        Assert.True(g.OnState[4, 0]);    // 拉杆关闭 → 火把点亮 → 灯亮

        g.Interact(0, 0);
        g.Tick();
        Assert.False(g.OnState[4, 0]);   // 拉杆开启 → 火把熄灭 → 灯灭
    }

    [Fact]
    public void Redstone_TorchClockOscillates()
    {
        var g = new RedstoneGrid(5, 1);
        g.Place(0, 0, SimBlock.Torch);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.Torch);
        g.Place(3, 0, SimBlock.Wire);
        g.Place(4, 0, SimBlock.Lamp);

        g.Tick();
        Assert.False(g.OnState[4, 0]);
        Assert.False(g.OnState[0, 0]);
        Assert.False(g.OnState[2, 0]);

        g.Tick();
        Assert.True(g.OnState[4, 0]);
        Assert.True(g.OnState[0, 0]);

        g.Tick();
        Assert.False(g.OnState[4, 0]);   // 每 Tick 交替，旧实现恒为静止
    }

    [Fact]
    public void Redstone_ButtonPulseLastsTenTicks()
    {
        var g = new RedstoneGrid(3, 1);
        g.Place(0, 0, SimBlock.Button);
        g.Place(1, 0, SimBlock.Lamp);
        g.Interact(0, 0);

        int onTicks = 0;
        for (int i = 0; i < 15; i++) { g.Tick(); if (g.OnState[1, 0]) onTicks++; }
        Assert.Equal(10, onTicks);       // 旧实现先减后采集，只有 9 Tick
    }

    [Fact]
    public void Redstone_LargeGridPropagationIsNotTruncated()
    {
        var g = new RedstoneGrid(256, 3);
        g.Place(255, 1, SimBlock.Lever);
        for (int x = 254; x >= 200; x--) g.Place(x, 1, SimBlock.RepeaterWest);
        g.Place(199, 1, SimBlock.Lamp);
        g.Interact(255, 1);
        // 中继器有 1 刻延迟，55 级链路需要逐级推进；这里给足 60 刻，
        // 验证的是传播不会被迭代上限截断，而不是"零延迟"这个错误语义。
        for (int i = 0; i < 60; i++) g.Tick();

        Assert.Equal(15, g.Strength[220, 1]);
        Assert.True(g.OnState[199, 1]);
    }

    [Fact]
    public void Redstone_RepeaterDelayAppliesToBothEdges()
    {
        var g = new RedstoneGrid(4, 1) { RepeaterDelay = 3 };
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.RepeaterEast);
        g.Place(2, 0, SimBlock.Lamp);

        g.Interact(0, 0);
        g.Tick(); Assert.False(g.OnState[2, 0]);   // 第 1 刻
        g.Tick(); Assert.False(g.OnState[2, 0]);   // 第 2 刻
        g.Tick(); Assert.True(g.OnState[2, 0]);    // 第 3 刻才导通

        g.Interact(0, 0);                          // 关闭也要延迟
        g.Tick(); Assert.True(g.OnState[2, 0]);
        g.Tick(); Assert.True(g.OnState[2, 0]);
        g.Tick(); Assert.False(g.OnState[2, 0]);
    }

    [Fact]
    public void Redstone_RepeaterNorthFacesNorth()
    {
        var g = new RedstoneGrid(5, 5);
        g.Place(2, 2, SimBlock.Lever);          // 中继器背面（南侧）
        g.Place(2, 1, SimBlock.RepeaterNorth);  // 朝北输出
        g.Place(2, 0, SimBlock.Lamp);           // 正面
        g.Place(3, 1, SimBlock.Lamp);           // 侧面，不应点亮
        g.Interact(2, 2);
        g.Tick();

        Assert.True(g.OnState[2, 0]);
        Assert.False(g.OnState[3, 1]);

        // 旋转为朝东后，输入应来自西侧；此时南侧拉杆不再能点亮它
        Assert.True(g.Rotate(2, 1));
        g.Tick();
        Assert.False(g.OnState[2, 0]);
    }

    [Fact]
    public void Redstone_LeverClickTogglesRegardlessOfHeldTool()
    {
        // 视图层现在只要左键点到拉杆就切换，不再要求先选中拉杆工具；
        // 核心层 Interact 本身必须对任意选中工具保持幂等可切换。
        var g = new RedstoneGrid(2, 1);
        g.Place(0, 0, SimBlock.Lever);
        Assert.False(g.OnState[0, 0]);
        Assert.True(g.Interact(0, 0));
        Assert.True(g.OnState[0, 0]);
        Assert.True(g.Interact(0, 0));
        Assert.False(g.OnState[0, 0]);
    }

    [Fact]
    public void Redstone_RemoveClearsStrengthImmediately()
    {
        var g = new RedstoneGrid(3, 1);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.Lamp);
        g.Interact(0, 0);
        Assert.Equal(14, g.Strength[1, 0]);

        g.Remove(0, 0);
        Assert.Equal(0, g.Strength[1, 0]);   // 旧实现残留到下一 Tick
        Assert.False(g.OnState[2, 0]);
    }

    [Fact]
    public void Redstone_RotateCyclesRepeaterFacing()
    {
        var g = new RedstoneGrid(3, 3);
        g.Place(1, 1, SimBlock.RepeaterEast);

        Assert.True(g.Rotate(1, 1));
        Assert.Equal(SimBlock.RepeaterSouth, g.Type[1, 1]);
        g.Rotate(1, 1);
        Assert.Equal(SimBlock.RepeaterWest, g.Type[1, 1]);
        g.Rotate(1, 1);
        Assert.Equal(SimBlock.RepeaterNorth, g.Type[1, 1]);
        g.Rotate(1, 1);
        Assert.Equal(SimBlock.RepeaterEast, g.Type[1, 1]);

        g.Place(0, 0, SimBlock.Wire);
        Assert.False(g.Rotate(0, 0));
    }

    [Fact]
    public void CurseForgeClient_UsesOfficialEndpoint_WhenApiKeyConfigured()
    {
        // 社区镜像 api.curse.tools 频繁 403；配置 Key 后必须切到官方接口
        var old = CurseForgeClient.ApiKey;
        try
        {
            CurseForgeClient.ApiKey = "test-key";
            Assert.Contains("api.curseforge.com", CurseForgeClient.BaseUrl);
        }
        finally
        {
            CurseForgeClient.ApiKey = old;
        }
    }

    [Fact]
    public void FromJson_KnownModType_UsesExactSchema()
    {
        // 已知模组走精确 schema：字段一一对应，不需要靠"猜结构"
        const string json = """
        {
          "type": "create:pressing",
          "ingredients": [ { "item": "minecraft:iron_ingot" } ],
          "results": [ { "item": "create:iron_sheet", "count": 1 } ]
        }
        """;
        var r = RecipeJsonSerializer.FromJson("test:pressing", json);

        Assert.NotNull(r);
        Assert.Equal(RecipeType.Machine, r!.Type);
        Assert.Equal("create:pressing", r.SchemaId);
        Assert.Single(r.MachineInputs);
        Assert.Equal("minecraft:iron_ingot", r.MachineInputs[0].Item);
        Assert.Single(r.MachineOutputs);
        Assert.Equal("create:iron_sheet", r.MachineOutputs[0].Item);
        Assert.Empty(r.UnsupportedKeys);   // 模板建了模的字段，不该报"不支持"
    }

    [Fact]
    public void FromJson_TrulyUnknownType_BecomesCustomInsteadOfThreeByThree()
    {
        // 未内置的模组：不猜结构、不强转 3×3，明确存为「自定义」并原样保留
        const string json = """
        { "type": "somemod:weird_machine", "whatever": [1, 2], "output": { "item": "somemod:thing" } }
        """;
        var r = RecipeJsonSerializer.FromJson("test:weird2", json);

        Assert.NotNull(r);
        Assert.Equal(RecipeType.Custom, r!.Type);
        Assert.Equal("somemod:weird_machine", r.CustomType);
        Assert.Contains("whatever", r.ExtraJson);
    }

    [Fact]
    public void FromJson_ThaumcraftInfusion_ParsesCoreInputAndAspects()
    {
        const string json = """
        {
          "type": "thaumcraft:infusion",
          "research": "BASE",
          "input": { "item": "minecraft:iron_ingot" },
          "ingredients": [ { "item": "minecraft:gold_ingot", "count": 4 }, { "tag": "minecraft:planks" } ],
          "aspects": { "ignis": 8, "terra": 4 },
          "result": { "item": "thaumcraft:thaumium_ingot", "count": 1 }
        }
        """;
        var r = RecipeJsonSerializer.FromJson("test:infusion", json);

        Assert.NotNull(r);
        Assert.Equal(RecipeType.Ritual, r!.Type);
        Assert.Equal("thaumcraft:infusion", r.SchemaId);
        Assert.Equal("BASE", r.Research);
        Assert.Equal(8, r.Aspects["ignis"]);
        Assert.Equal(4, r.Aspects["terra"]);
        // 核心物品在首位，其余为注魔材料——统一放在 MachineInputs，编辑器只需一个输入区
        Assert.Equal(3, r.MachineInputs.Count);
        Assert.Equal("minecraft:iron_ingot", r.MachineInputs[0].Item);
        Assert.Equal(4, r.MachineInputs[1].Count);
        Assert.Equal("#minecraft:planks", r.MachineInputs[2].Tag);
        Assert.Equal("thaumcraft:thaumium_ingot", r.Result.Item);
    }

    [Fact]
    public void MachineRecipe_RoundTripsThroughCreateCrushingSchema()
    {
        var r = new RecipeDefinition
        {
            Id = "test:crushing",
            Type = RecipeType.Machine,
            SchemaId = "create:crushing",
            ProcessTime = 120,
            MachineInputs =
            {
                new RecipeStack { Item = "minecraft:iron_ore", Count = 2 }
            },
            MachineOutputs =
            {
                new ResultSpec { Item = "create:crushed_iron", Count = 1 },
                new ResultSpec { Item = "create:iron_dust", Count = 1, Chance = 0.25 }
            }
        };

        var json = RecipeJsonSerializer.ToDatapackJson(r);
        Assert.NotNull(json);
        Assert.Contains("create:crushing", json);
        Assert.Contains("processingTime", json);   // 该模板才需要时间字段

        var back = RecipeJsonSerializer.FromJson(r.Id, json!);
        Assert.NotNull(back);
        Assert.Equal("create:crushing", back!.SchemaId);
        Assert.Equal(120, back.ProcessTime);
        Assert.Single(back.MachineInputs);
        Assert.Equal(2, back.MachineInputs[0].Count);
        Assert.Equal(2, back.MachineOutputs.Count);
        Assert.Equal(0.25, back.MachineOutputs[1].Chance, 3);
    }

    [Fact]
    public void MachineRecipe_TagIngredient_ExportsWithoutHashPrefix()
    {
        // 内部模型统一把标签存成 "#minecraft:planks"，但数据包/模组 schema 的 "tag"
        // 字段只接受不带 # 的资源位置。旧实现 StackJson 直接写出带 # 的值，
        // 导致 Create/Mekanism/Thermal 等机器配方在游戏里匹配不到任何物品。
        var r = new RecipeDefinition
        {
            Id = "test:tag_crushing",
            Type = RecipeType.Machine,
            SchemaId = "create:crushing",
            ProcessTime = 100,
            MachineInputs =
            {
                new RecipeStack { Tag = "#minecraft:planks", Count = 1 },
                new RecipeStack { Tag = "#forge:ores/iron", Count = 2 },
            },
            MachineOutputs = { new ResultSpec { Item = "create:iron_dust", Count = 1 } }
        };

        var json = RecipeJsonSerializer.ToDatapackJson(r);
        Assert.NotNull(json);

        // 导出的 "tag" 字段不得带 # 前缀
        Assert.DoesNotContain("#minecraft:planks", json);
        Assert.DoesNotContain("#forge:ores/iron", json);
        Assert.Contains("\"tag\":\"minecraft:planks\"", json!.Replace(" ", ""));
        Assert.Contains("\"tag\":\"forge:ores/iron\"", json.Replace(" ", ""));

        // 重新解析后内部表示应恢复成带 # 的形式（往返对称）
        var back = RecipeJsonSerializer.FromJson(r.Id, json);
        Assert.NotNull(back);
        Assert.Equal(2, back!.MachineInputs.Count);
        Assert.Equal("#minecraft:planks", back.MachineInputs[0].Tag);
        Assert.Equal("#forge:ores/iron", back.MachineInputs[1].Tag);
    }

    [Fact]
    public void VanillaShapeless_TagIngredient_ExportsWithoutHashPrefix()
    {
        // 与上面同源的缺陷：无序合成走 IngJson 已正确去 #，此处锁定两种路径行为一致。
        var r = new RecipeDefinition
        {
            Id = "test:tag_shapeless",
            Type = RecipeType.CraftingShapeless,
            ShapelessIngredients =
            {
                new IngredientSpec { Tag = "#minecraft:planks" },
                new IngredientSpec { Item = "minecraft:stick" },
            },
            Result = new ResultSpec { Item = "minecraft:crafting_table", Count = 1 }
        };

        var json = RecipeJsonSerializer.ToDatapackJson(r);
        Assert.NotNull(json);
        Assert.DoesNotContain("#minecraft:planks", json);
        Assert.Contains("minecraft:planks", json);

        var back = RecipeJsonSerializer.FromJson(r.Id, json!);
        Assert.NotNull(back);
        Assert.Equal(2, back!.ShapelessIngredients.Count);
        Assert.Equal("#minecraft:planks", back.ShapelessIngredients[0].Tag);
    }

    [Fact]
    public void MekanismRecipe_WritesNestedInputOutputShape()
    {
        var r = new RecipeDefinition
        {
            Id = "test:enriching",
            Type = RecipeType.Machine,
            SchemaId = "mekanism:enriching",
            MachineInputs = { new RecipeStack { Item = "minecraft:iron_ore", Count = 1 } },
            MachineOutputs = { new ResultSpec { Item = "mekanism:enriched_iron", Count = 2 } }
        };

        var json = RecipeJsonSerializer.ToDatapackJson(r);
        Assert.NotNull(json);
        // Mekanism 用的是 input.ingredient / output 的嵌套结构，不是 Create 的平铺数组
        Assert.Contains("\"input\"", json);
        Assert.Contains("\"ingredient\"", json);
        Assert.Contains("\"output\"", json);
        Assert.DoesNotContain("\"ingredients\"", json);

        var back = RecipeJsonSerializer.FromJson(r.Id, json!);
        Assert.NotNull(back);
        Assert.Single(back!.MachineInputs);
        Assert.Equal("minecraft:iron_ore", back.MachineInputs[0].Item);
        Assert.Equal(2, back.MachineOutputs[0].Count);
    }

    [Fact]
    public void BotaniaRitual_UsesManaAndFlattensCounts()
    {
        var r = new RecipeDefinition
        {
            Id = "test:runic",
            Type = RecipeType.Ritual,
            SchemaId = "botania:runic_altar",
            Mana = 5200,
            MachineInputs = { new RecipeStack { Item = "botania:mana_petal", Count = 3 } },
            MachineOutputs = { new ResultSpec { Item = "botania:rune_water" } }
        };

        var json = RecipeJsonSerializer.ToDatapackJson(r);
        Assert.NotNull(json);
        Assert.Contains("mana", json);
        Assert.Contains("output", json);

        var back = RecipeJsonSerializer.FromJson(r.Id, json!);
        Assert.NotNull(back);
        Assert.Equal("botania:runic_altar", back!.SchemaId);
        Assert.Equal(5200, back.Mana);
        // 符文祭坛的 ingredients 没有 count 字段，数量 3 必须展开成 3 条
        Assert.Equal(3, back.MachineInputs.Count);
        Assert.Equal("botania:rune_water", back.Result.Item);
    }

    [Fact]
    public void CustomRecipe_PreservesUnknownFieldsVerbatim()
    {
        // 完全无法归类的模组配方必须原样保留，连未知键都不能丢
        const string json = """
        {
          "type": "yourmod:weird_machine",
          "customField": { "nested": [1, 2, 3] },
          "output": [ { "item": "yourmod:thing", "count": 2 } ]
        }
        """;
        var r = RecipeJsonSerializer.FromJson("test:weird", json);
        Assert.NotNull(r);
        Assert.Equal(RecipeType.Custom, r!.Type);

        var exported = RecipeJsonSerializer.ToDatapackJson(r);
        Assert.NotNull(exported);
        Assert.Contains("weird_machine", exported);
        Assert.Contains("customField", exported);
        Assert.Contains("nested", exported);
    }

    [Fact]
    public void Export_RefusesModdedRecipeWithoutSchema()
    {
        // 没有命中 schema 的机器配方必须拒绝导出，而不是写一份模组不认的"假配方"
        var r = new RecipeDefinition
        {
            Id = "test:no_schema",
            Type = RecipeType.Machine,
            MachineInputs = { new RecipeStack { Item = "minecraft:iron_ingot" } },
            MachineOutputs = { new ResultSpec { Item = "create:iron_sheet" } }
        };
        Assert.Null(RecipeJsonSerializer.ToDatapackJson(r));

        var root = TestSupport.CreateTempDir();
        try
        {
            var files = RecipeJsonSerializer.ExportToDatapack(new[] { r }, root, "mymod", 15, out var skipped);
            Assert.Contains("test:no_schema", skipped);
            Assert.False(File.Exists(Path.Combine(root, "data", "mymod", "recipes", "no_schema.json")));
            Assert.True(File.Exists(Path.Combine(root, "pack.mcmeta")));   // 数据包本身仍然生成
        }
        finally { TestSupport.DeleteTempDir(root); }
    }

    [Fact]
    public void Validator_FlagsMachineWithoutSchema()
    {
        var r = new RecipeDefinition
        {
            Id = "test:m",
            Type = RecipeType.Machine,
            MachineInputs = { new RecipeStack { Item = "minecraft:iron_ingot", Count = 1 } },
            MachineOutputs = { new ResultSpec { Item = "create:iron_sheet" } }
        };
        var issues = RecipeValidator.Validate(r);
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("未选择模组配方模板"));
    }

    [Fact]
    public void Validator_FlagsMachineWithNoOutputs()
    {
        var r = new RecipeDefinition
        {
            Id = "test:m",
            Type = RecipeType.Machine,
            SchemaId = "create:pressing",
            MachineInputs = { new RecipeStack { Item = "minecraft:iron_ingot", Count = 1 } }
        };
        var issues = RecipeValidator.Validate(r);
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("没有任何产物"));
    }

    [Fact]
    public void Validator_EnforcesSchemaInputCount()
    {
        // create:deploying 必须恰好 2 项输入
        var r = new RecipeDefinition
        {
            Id = "test:deploy",
            Type = RecipeType.Machine,
            SchemaId = "create:deploying",
            MachineInputs = { new RecipeStack { Item = "minecraft:iron_ingot" } },
            MachineOutputs = { new ResultSpec { Item = "create:iron_sheet" } }
        };
        var issues = RecipeValidator.Validate(r);
        Assert.Contains(issues, i => i.Message.Contains("恰好 2 项输入"));
    }

    [Fact]
    public void Validator_AcceptsWellFormedMachineRecipe()
    {
        var r = new RecipeDefinition
        {
            Id = "test:m",
            Type = RecipeType.Machine,
            SchemaId = "create:pressing",
            ProcessTime = 100,
            MachineInputs = { new RecipeStack { Item = "minecraft:iron_ingot", Count = 1 } },
            MachineOutputs = { new ResultSpec { Item = "create:iron_sheet", Count = 1 } }
        };
        var issues = RecipeValidator.Validate(r);
        Assert.DoesNotContain(issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Validator_WarnsAboutUnmodelledKeys()
    {
        // 模板没建模的字段要明确警告，而不是悄悄塞进 ExtraJson 再合并回去
        var r = new RecipeDefinition
        {
            Id = "test:w",
            Type = RecipeType.Machine,
            SchemaId = "create:pressing",
            MachineInputs = { new RecipeStack { Item = "minecraft:iron_ingot" } },
            MachineOutputs = { new ResultSpec { Item = "create:iron_sheet" } },
            UnsupportedKeys = { "weirdField" }
        };
        var issues = RecipeValidator.Validate(r);
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("weirdField"));
    }

    [Fact]
    public void Validator_FlagsCustomRecipeWithBrokenExtraJson()
    {
        var r = new RecipeDefinition
        {
            Id = "test:c",
            Type = RecipeType.Custom,
            CustomType = "test:custom",
            ExtraJson = "{ not json "
        };
        var issues = RecipeValidator.Validate(r);
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("配方 JSON"));
    }


    [Fact]
    public void RecipeStack_ParsesXPrefixCount()
    {
        var s = RecipeStack.Parse("minecraft:coal x16");
        Assert.Equal("minecraft:coal", s.Item);
        Assert.Equal(16, s.Count);

        // 不能把 ID 里的 x 当作数量分隔符
        var box = RecipeStack.Parse("minecraft:box");
        Assert.Equal("minecraft:box", box.Item);
        Assert.Equal(1, box.Count);
    }

    // ================= 红石：补齐的元件与强/弱充能语义 =================

    [Fact]
    public void Redstone_WeakBlockPowerDoesNotFeedAnotherWire()
    {
        // 导线只能「弱充能」方块；弱充能方块不能再给导线供电。
        // 这是经典规则：导线 → 方块 → 导线 不通，而旧实现里方块只是个纯导体，会错误地把信号传下去。
        var g = new RedstoneGrid(6, 1);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.SolidBlock);
        g.Place(3, 0, SimBlock.Wire);
        g.Place(4, 0, SimBlock.Lamp);
        g.Interact(0, 0);
        g.Tick();

        Assert.Equal(14, g.Strength[1, 0]);   // 导线本身通电（来自拉杆的直接能量）
        Assert.Equal(14, g.Strength[2, 0]);   // 方块被弱充能
        Assert.Equal(0, g.Strength[3, 0]);    // 但不再向第二段导线供电
        Assert.False(g.OnState[4, 0]);
    }

    [Fact]
    public void Redstone_WeakBlockPowerStillDrivesRepeater()
    {
        // 弱充能方块虽然不通导线，但仍能激活中继器/火把等元件。
        var g = new RedstoneGrid(6, 1);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.SolidBlock);
        g.Place(3, 0, SimBlock.RepeaterEast);
        g.Place(4, 0, SimBlock.Lamp);
        g.Interact(0, 0);
        for (int i = 0; i < 3; i++) g.Tick();

        Assert.True(g.OnState[4, 0]);
    }

    [Fact]
    public void Redstone_StrongPowerFromRepeaterFeedsWire()
    {
        // 中继器朝方块输出 → 方块被「强充能」→ 可以向相邻导线供电。
        var g = new RedstoneGrid(6, 1);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.RepeaterEast);
        g.Place(2, 0, SimBlock.SolidBlock);
        g.Place(3, 0, SimBlock.Wire);
        g.Place(4, 0, SimBlock.Lamp);
        g.Interact(0, 0);
        for (int i = 0; i < 3; i++) g.Tick();

        Assert.Equal(15, g.Strength[2, 0]);
        Assert.Equal(14, g.Strength[3, 0]);
        Assert.True(g.OnState[4, 0]);
    }

    [Fact]
    public void Redstone_RedstoneBlockIsConstantSource()
    {
        var g = new RedstoneGrid(4, 1);
        g.Place(0, 0, SimBlock.RedstoneBlock);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.Lamp);
        g.Tick();

        Assert.Equal(14, g.Strength[1, 0]);
        Assert.True(g.OnState[2, 0]);
        Assert.False(g.Tick());   // 恒定电源，不该持续变化
    }

    [Fact]
    public void Redstone_ComparatorComparesRearAgainstSide()
    {
        // 背面 14 > 侧面 12 → 比较模式原样输出背面的模拟量 14
        var g = new RedstoneGrid(5, 3);
        g.Place(1, 1, SimBlock.Lever);      // 背面电源
        g.Place(2, 1, SimBlock.Wire);       // 14
        g.Place(3, 1, SimBlock.ComparatorEast);
        g.Place(0, 0, SimBlock.Lever);      // 侧面电源（长导线 → 12）
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.Wire);
        g.Place(3, 0, SimBlock.Wire);
        g.Interact(1, 1);
        g.Interact(0, 0);
        for (int i = 0; i < 3; i++) g.Tick();

        Assert.Equal(14, g.Strength[2, 1]);
        Assert.Equal(12, g.Strength[3, 0]);
        Assert.Equal(14, g.ComparatorOutput[3, 1]);
    }

    [Fact]
    public void Redstone_ComparatorSubtractModeSubtractsSide()
    {
        var g = new RedstoneGrid(5, 3);
        g.Place(1, 1, SimBlock.Lever);
        g.Place(2, 1, SimBlock.Wire);       // 14
        g.Place(3, 1, SimBlock.ComparatorEast);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.Wire);
        g.Place(3, 0, SimBlock.Wire);       // 12
        g.Interact(1, 1);
        g.Interact(0, 0);
        for (int i = 0; i < 3; i++) g.Tick();
        Assert.Equal(14, g.ComparatorOutput[3, 1]);

        g.ToggleComparatorMode(3, 1);       // 切成减法模式
        for (int i = 0; i < 3; i++) g.Tick();
        Assert.Equal(2, g.ComparatorOutput[3, 1]);
    }

    [Fact]
    public void Redstone_ComparatorZerosWhenSideIsStronger()
    {
        var g = new RedstoneGrid(5, 3);
        g.Place(2, 1, SimBlock.Wire);       // 背面靠一个短路拉杆，强度低
        g.Place(1, 1, SimBlock.Wire);
        g.Place(0, 1, SimBlock.Lever);
        g.Place(3, 1, SimBlock.ComparatorEast);
        g.Place(3, 0, SimBlock.Lever);      // 侧面满 15
        g.Interact(0, 1);
        g.Interact(3, 0);
        for (int i = 0; i < 3; i++) g.Tick();

        // 背面 14、侧面 15 → 比较模式输出 0
        Assert.Equal(0, g.ComparatorOutput[3, 1]);
    }

    [Fact]
    public void Redstone_ObserverPulsesOneTickOnStateChange()
    {
        // 观察器探测「方块状态变化」（火把亮灭），输出 1 刻脉冲；强度变化不触发。
        var g = new RedstoneGrid(6, 1);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.Torch);      // 被拉杆反相
        g.Place(3, 0, SimBlock.ObserverEast);   // 探测西侧火把，输出向东
        g.Place(4, 0, SimBlock.Lamp);

        for (int i = 0; i < 3; i++) g.Tick();
        Assert.True(g.OnState[2, 0]);
        Assert.False(g.OnState[4, 0]);

        g.Interact(0, 0);                   // 火把随之熄灭
        g.Tick();                           // 本刻检测到变化，脉冲排队
        Assert.False(g.OnState[2, 0]);
        Assert.False(g.OnState[4, 0]);

        g.Tick();                           // 脉冲生效
        Assert.True(g.OnState[4, 0]);

        g.Tick();                           // 脉冲只有 1 刻
        Assert.False(g.OnState[4, 0]);
    }

    [Fact]
    public void Redstone_ObserverIgnoresPureStrengthChanges()
    {
        // 原版观察器不把「导线信号强度变化」当作方块状态变化
        var g = new RedstoneGrid(6, 1);
        g.Place(0, 0, SimBlock.Lever);
        g.Place(1, 0, SimBlock.Wire);
        g.Place(2, 0, SimBlock.Wire);
        g.Place(3, 0, SimBlock.ObserverEast);   // 探测西侧导线
        g.Place(4, 0, SimBlock.Lamp);

        for (int i = 0; i < 3; i++) g.Tick();
        g.Interact(0, 0);
        for (int i = 0; i < 4; i++) g.Tick();

        Assert.Equal(14, g.Strength[1, 0]);   // 导线确实通电了
        Assert.False(g.OnState[4, 0]);        // 但没有触发观察器
    }

    [Fact]
    public void Redstone_RepeaterIsLockedBySideRepeater()
    {
        // 侧面指向自己的通电中继器会锁住中继器输出（原版 locking）
        var g = new RedstoneGrid(6, 4);
        g.Place(3, 2, SimBlock.RepeaterEast);   // A：被锁目标
        g.Place(2, 2, SimBlock.Lever);          // A 的背面输入
        g.Place(3, 1, SimBlock.RepeaterSouth);  // B：输出指向 A 的侧面
        g.Place(3, 0, SimBlock.Lever);          // B 的背面输入
        g.Place(4, 2, SimBlock.Lamp);

        g.Interact(3, 0);                        // 先让 B 通电 → 锁住 A
        for (int i = 0; i < 3; i++) g.Tick();
        Assert.True(g.RepeaterPowered[3, 1]);
        Assert.False(g.RepeaterPowered[3, 2]);

        g.Interact(2, 2);                        // A 有输入，但被锁住 → 不输出
        for (int i = 0; i < 4; i++) g.Tick();
        Assert.False(g.RepeaterPowered[3, 2]);
        Assert.False(g.OnState[4, 2]);

        g.Interact(3, 0);                        // 解除锁存
        for (int i = 0; i < 4; i++) g.Tick();
        Assert.True(g.RepeaterPowered[3, 2]);
        Assert.True(g.OnState[4, 2]);
    }

    [Fact]
    public void Redstone_RotateCoversComparatorAndObserver()
    {
        var g = new RedstoneGrid(3, 3);
        g.Place(1, 1, SimBlock.ComparatorEast);
        Assert.True(g.Rotate(1, 1));
        Assert.Equal(SimBlock.ComparatorSouth, g.Type[1, 1]);

        g.Place(0, 0, SimBlock.ObserverNorth);
        Assert.True(g.Rotate(0, 0));
        Assert.Equal(SimBlock.ObserverEast, g.Type[0, 0]);

        Assert.True(RedstoneGrid.IsDirectional(SimBlock.ObserverWest));
        Assert.False(RedstoneGrid.IsDirectional(SimBlock.Wire));
    }

    // ================= 代码格式化 =================

    [Fact]
    public void FormatCode_IndentsNestedBlocks()
    {
        string src = "public class A {\npublic void f() {\nint x = 1;\n}\n}\n";
        string outp = CodeAssist.FormatCode(src);

        var lines = outp.TrimEnd().Split('\n');
        Assert.Equal("public class A {", lines[0]);
        Assert.Equal("    public void f() {", lines[1]);
        Assert.Equal("        int x = 1;", lines[2]);
        Assert.Equal("    }", lines[3]);
        Assert.Equal("}", lines[4]);
    }

    [Fact]
    public void FormatCode_BracesInsideStringAndLineComment_DoNotShiftIndent()
    {
        // 旧实现用 line.EndsWith("{") 判定缩进，字符串/注释里的花括号会把后续缩进带偏：
        // "String s = \"{\";" 与 "int y = 2; // }" 都会误判。
        string src = "void f() {\nString s = \"{\";\nint y = 2; // }\nif (y > 0) {\ny++;\n}\n}\n";
        string outp = CodeAssist.FormatCode(src);
        var lines = outp.TrimEnd().Split('\n');

        Assert.Equal("void f() {", lines[0]);
        Assert.Equal("    String s = \"{\";", lines[1]);
        Assert.Equal("    int y = 2; // }", lines[2]);
        Assert.Equal("    if (y > 0) {", lines[3]);
        Assert.Equal("        y++;", lines[4]);
        Assert.Equal("    }", lines[5]);
        Assert.Equal("}", lines[6]);
    }

    [Fact]
    public void FormatCode_BlockCommentSpanningLines_KeepsIndentStable()
    {
        string src = "class A {\n/* start {\nstill comment }\nend */\nint x;\n}\n";
        string outp = CodeAssist.FormatCode(src);
        var lines = outp.TrimEnd().Split('\n');

        Assert.Equal("class A {", lines[0]);
        Assert.Equal("    /* start {", lines[1]);
        Assert.Equal("    still comment }", lines[2]);
        Assert.Equal("    end */", lines[3]);
        Assert.Equal("    int x;", lines[4]);   // 块注释内的 { } 不得改变缩进
        Assert.Equal("}", lines[5]);
    }

    [Fact]
    public void FormatCode_ElseOnClosingBraceLine_KeepsSingleLevelDedent()
    {
        string src = "void f() {\nif (a) {\nb();\n} else {\nc();\n}\n}\n";
        string outp = CodeAssist.FormatCode(src);
        var lines = outp.TrimEnd().Split('\n');

        Assert.Equal("void f() {", lines[0]);
        Assert.Equal("    if (a) {", lines[1]);
        Assert.Equal("        b();", lines[2]);
        Assert.Equal("    } else {", lines[3]);
        Assert.Equal("        c();", lines[4]);
        Assert.Equal("    }", lines[5]);
        Assert.Equal("}", lines[6]);
    }

    [Fact]
    public void FormatCode_SwitchCaseLabels_OutdentOneLevel()
    {
        string src = "void f() {\nswitch (x) {\ncase 1:\nfoo();\nbreak;\ndefault:\nbar();\n}\n}\n";
        string outp = CodeAssist.FormatCode(src);
        var lines = outp.TrimEnd().Split('\n');

        Assert.Equal("void f() {", lines[0]);
        Assert.Equal("    switch (x) {", lines[1]);
        Assert.Equal("    case 1:", lines[2]);
        Assert.Equal("        foo();", lines[3]);
        Assert.Equal("        break;", lines[4]);
        Assert.Equal("    default:", lines[5]);
        Assert.Equal("        bar();", lines[6]);
        Assert.Equal("    }", lines[7]);
        Assert.Equal("}", lines[8]);
    }

    [Fact]
    public void FormatCode_UnbalancedInput_DoesNotThrowOrProduceBlankPadding()
    {
        // 用户正在输入时括号必然短暂不配对：格式化不能抛异常，也不能产生纯空格行/负缩进
        foreach (var src in new[] { "}}}}\nint x;\n", "{{{{\nint x;\n", "", "\n\n\n", "class A { }" })
        {
            var ex = Record.Exception(() => CodeAssist.FormatCode(src));
            Assert.Null(ex);

            foreach (var line in CodeAssist.FormatCode(src).Split('\n'))
            {
                // 不得出现"只有空白字符"的行（缩进写了但没内容）
                Assert.False(line.Length > 0 && line.Trim().Length == 0, "格式化结果出现只有空白的行");
                // 不得出现行尾空白
                Assert.Equal(line.TrimEnd(), line);
            }
        }
    }

    // ================= 静态检查误报 =================

    [Fact]
    public void JsonSuggestion_UrlInValue_DoesNotReportCommentWarning()
    {
        // 旧实现用 code.Contains("//") 判断注释，"https://..." 会被误报为"JSON 不支持注释"
        string json = """
        {
          "mod": {
            "homepage": "https://example.com/my-mod",
            "issues": "https://github.com/me/mod/issues"
          }
        }
        """;
        var tips = DevAssistant.GetSuggestions(json, "mods.toml.json", null);
        Assert.DoesNotContain(tips, t => t.Title.Contains("注释", StringComparison.Ordinal));
    }

    [Fact]
    public void JsonSuggestion_RealLineComment_StillReported()
    {
        // 修复误报后必须仍然抓得到真正的 // 注释
        string json = "{\n  // 这是注释\n  \"a\": 1\n}\n";
        var tips = DevAssistant.GetSuggestions(json, "recipe.json", null);
        Assert.Contains(tips, t => t.Title.Contains("注释", StringComparison.Ordinal));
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

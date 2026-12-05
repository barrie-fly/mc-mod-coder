using System.Text.Json.Nodes;
using MCModCoder.Core.Models;

namespace MCModCoder.Core.Serialization;

/// <summary>
/// 一个具体模组的配方序列化适配器。
/// 每个 schema 都精确描述目标模组认识的那几个字段，导出时只写这些字段——
/// 不再把「不认识的键」统统塞进 ExtraJson 再原样合并回去（那种做法等于假装支持）。
/// </summary>
public sealed class ModRecipeSchema
{
    /// <summary>目标模组的 recipe serializer ID（= 导出 JSON 的 type）</summary>
    public required string Id { get; init; }
    /// <summary>所属模组名，仅用于界面分组显示</summary>
    public required string Mod { get; init; }
    /// <summary>中文名，仅用于界面显示</summary>
    public required string Name { get; init; }
    /// <summary>归入哪一类（机器处理 / 魔法仪式）</summary>
    public required RecipeType Kind { get; init; }

    // ---- 该 schema 需要哪些附加字段（决定编辑器显示哪些输入框）----
    public bool HasTime { get; init; }
    public bool HasEnergy { get; init; }
    public bool HasChance { get; init; }
    public bool HasHeat { get; init; }
    /// <summary>是否需要流体字段（Create 注液/灌装类配方缺 fluid 会被模组拒绝加载）</summary>
    public bool HasFluid { get; init; }
    public bool HasMana { get; init; }
    public bool HasBlood { get; init; }
    public bool HasResearch { get; init; }
    public bool HasAspects { get; init; }
    public bool HasTier { get; init; }
    public bool HasTool { get; init; }
    public bool HasStages { get; init; }

    public string InputHint { get; init; } = "输入（每行一项，空格后可跟数量）";
    public string OutputHint { get; init; } = "产物（每行一项，可跟数量和概率）";

    public required Func<ModRecipeSchema, RecipeDefinition, JsonObject> Build { get; init; }
    public required Action<ModRecipeSchema, RecipeDefinition, JsonObject> Fill { get; init; }

    public override string ToString() => $"{Mod} · {Name} ({Id})";
}

/// <summary>模组配方 schema 注册表：已知模组走精确 schema，未知模组不得伪造结构。</summary>
public static class ModRecipeSchemas
{
    private static readonly List<ModRecipeSchema> _all = new();
    private static readonly Dictionary<string, ModRecipeSchema> _byId = new(StringComparer.Ordinal);

    static ModRecipeSchemas()
    {
        // ================= Create（机械动力）=================
        Add(new ModRecipeSchema
        {
            Id = "create:pressing", Mod = "Create", Name = "压板", Kind = RecipeType.Machine,
            InputHint = "输入（压板只能有 1 项，每行一项）",
            Build = BuildCreateLike, Fill = FillCreateLike
        });
        Add(new ModRecipeSchema
        {
            Id = "create:mixing", Mod = "Create", Name = "搅拌", Kind = RecipeType.Machine,
            HasHeat = true,
            InputHint = "输入（可多项，每行一项，空格后可跟数量）",
            Build = BuildCreateLike, Fill = FillCreateLike
        });
        Add(new ModRecipeSchema
        {
            Id = "create:crushing", Mod = "Create", Name = "粉碎轮", Kind = RecipeType.Machine,
            HasTime = true, HasChance = true,
            Build = BuildCreateLike, Fill = FillCreateLike
        });
        Add(new ModRecipeSchema
        {
            Id = "create:cutting", Mod = "Create", Name = "切割", Kind = RecipeType.Machine,
            HasTime = true,
            Build = BuildCreateLike, Fill = FillCreateLike
        });
        Add(new ModRecipeSchema
        {
            Id = "create:splashing", Mod = "Create", Name = "洗涤", Kind = RecipeType.Machine,
            HasChance = true,
            Build = BuildCreateLike, Fill = FillCreateLike
        });
        Add(new ModRecipeSchema
        {
            Id = "create:filling", Mod = "Create", Name = "注液", Kind = RecipeType.Machine,
            HasChance = true, HasFluid = true,
            InputHint = "输入（被灌装的物品，每行一项）",
            Build = BuildCreateLike, Fill = FillCreateLike
        });
        Add(new ModRecipeSchema
        {
            Id = "create:deploying", Mod = "Create", Name = "机械手", Kind = RecipeType.Machine,
            InputHint = "输入（恰好 2 项：被加工物 + 手持物）",
            Build = BuildCreateLike, Fill = FillCreateLike
        });

        // ================= Mekanism（通用机械）=================
        foreach (var (id, name) in new[]
        {
            ("mekanism:enriching", "富集"),
            ("mekanism:crushing", "粉碎"),
            ("mekanism:smelting", "冶金"),
            ("mekanism:purifying", "提纯"),
            ("mekanism:injecting", "灌注"),
            ("mekanism:compressing", "压缩"),
            ("mekanism:combining", "混合"),
        })
        {
            Add(new ModRecipeSchema
            {
                Id = id, Mod = "Mekanism", Name = name, Kind = RecipeType.Machine,
                HasChance = true,
                InputHint = "输入（第 1 项为主输入；混合类配方第 2 项为附加输入）",
                Build = BuildMekanism, Fill = FillMekanism
            });
        }

        // ================= Thermal（热力）=================
        foreach (var (id, name) in new[]
        {
            ("thermal:pulverizer", "磨粉机"),
            ("thermal:smelter", "感应炉"),
            ("thermal:centrifuge", "离心机"),
            ("thermal:crucible", "熔炼炉"),
        })
        {
            Add(new ModRecipeSchema
            {
                Id = id, Mod = "Thermal", Name = name, Kind = RecipeType.Machine,
                HasEnergy = true, HasChance = true,
                InputHint = "输入（每行一项）",
                Build = BuildThermal, Fill = FillThermal
            });
        }

        // ================= Farmer's Delight（农夫乐事）=================
        Add(new ModRecipeSchema
        {
            Id = "farmersdelight:cutting", Mod = "Farmer's Delight", Name = "砧板切割", Kind = RecipeType.Machine,
            HasTool = true, HasChance = true,
            InputHint = "输入（每行一项）",
            Build = BuildCutting, Fill = FillCutting
        });

        // ================= Botania（植物魔法）=================
        Add(new ModRecipeSchema
        {
            Id = "botania:runic_altar", Mod = "Botania", Name = "符文祭坛", Kind = RecipeType.Ritual,
            HasMana = true,
            InputHint = "供品（每行一项；数量会展开成多条 ingredients）",
            OutputHint = "产物（符文祭坛只支持 1 个产物、无数量与概率）",
            Build = BuildBotaniaAltar, Fill = FillBotaniaAltar
        });
        Add(new ModRecipeSchema
        {
            Id = "botania:petal_apothecary", Mod = "Botania", Name = "花瓣药钵", Kind = RecipeType.Ritual,
            HasTool = true,
            InputHint = "花瓣（每行一项；数量会展开成多条 ingredients）",
            OutputHint = "产物（只支持 1 个产物、无数量与概率）",
            Build = BuildBotaniaApothecary, Fill = FillBotaniaApothecary
        });

        // ================= Thaumcraft（神秘时代）=================
        Add(new ModRecipeSchema
        {
            Id = "thaumcraft:infusion", Mod = "Thaumcraft", Name = "注魔祭坛", Kind = RecipeType.Ritual,
            HasResearch = true, HasAspects = true,
            InputHint = "第 1 项 = 中心物品（input），其余为注魔材料（ingredients）",
            Build = BuildThaumcraft, Fill = FillThaumcraft
        });
        Add(new ModRecipeSchema
        {
            Id = "thaumcraft:crucible", Mod = "Thaumcraft", Name = "坩埚", Kind = RecipeType.Ritual,
            HasAspects = true,
            InputHint = "第 1 项 = 投入物品，其余为额外材料",
            Build = BuildThaumcraft, Fill = FillThaumcraft
        });

        // ================= Ars Nouveau（新生魔艺）=================
        Add(new ModRecipeSchema
        {
            Id = "ars_nouveau:imbuement", Mod = "Ars Nouveau", Name = "灌注台", Kind = RecipeType.Ritual,
            HasEnergy = true,
            InputHint = "输入（灌注台只取第 1 项）",
            Build = BuildArsImbuement, Fill = FillArsImbuement
        });

        // ================= Blood Magic（血魔法）=================
        Add(new ModRecipeSchema
        {
            Id = "bloodmagic:altar", Mod = "Blood Magic", Name = "血之祭坛", Kind = RecipeType.Ritual,
            HasTier = true, HasBlood = true,
            InputHint = "输入（祭坛只取第 1 项）",
            Build = BuildBloodAltar, Fill = FillBloodAltar
        });

        // ================= 通用多阶段 =================
        Add(new ModRecipeSchema
        {
            Id = "mcmcoder:stages", Mod = "通用", Name = "多阶段合成", Kind = RecipeType.Ritual,
            HasStages = true,
            InputHint = "（多阶段配方按「阶段」编辑，见下方阶段列表）",
            Build = BuildStages, Fill = FillStages
        });
    }

    private static void Add(ModRecipeSchema s)
    {
        _all.Add(s);
        _byId[s.Id] = s;
    }

    public static IReadOnlyList<ModRecipeSchema> All => _all;

    public static IEnumerable<ModRecipeSchema> ForKind(RecipeType kind) => _all.Where(s => s.Kind == kind);

    public static ModRecipeSchema? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : _byId.GetValueOrDefault(id.Trim());

    /// <summary>按 JSON 里的 type 找 schema（未知返回 null，调用方据此走 Custom 原样保留）</summary>
    public static ModRecipeSchema? Match(string? typeId, JsonObject? root = null)
    {
        var byType = Find(typeId);
        if (byType != null) return byType;
        if (root != null)
        {
            // 极少数模组把真实 serializer 放在别的键里
            foreach (var key in new[] { "serializer", "recipeType", "recipe_type" })
                if (RecipeJson.GetStr(root, key) is { Length: > 0 } alt && Find(alt) is { } picked)
                    return picked;
        }
        return null;
    }

    /// <summary>按 schema 导出；未选择 schema 时返回 null（由调用方判定为「无法导出」）。</summary>
    public static JsonObject? Build(RecipeDefinition r)
    {
        var s = Find(r.SchemaId);
        return s == null ? null : s.Build(s, r);
    }

    /// <summary>按 schema 回填；schema 未建模的键记入 UnsupportedKeys 供校验器警告。</summary>
    public static void Fill(ModRecipeSchema schema, RecipeDefinition r, JsonObject root)
    {
        schema.Fill(schema, r, root);

        r.UnsupportedKeys.Clear();
        foreach (var (key, _) in root)
            if (!_universalKeys.Contains(key) && !KnownKeysOf(schema).Contains(key))
                r.UnsupportedKeys.Add(key);

        // Result 只是首个产物的显示镜像，始终跟 MachineOutputs 保持一致
        var first = r.MachineOutputs.FirstOrDefault(o => !RecipeJson.IsAir(o.Item));
        r.Result = first ?? new ResultSpec { Item = "" };
    }

    private static readonly HashSet<string> _universalKeys = new(StringComparer.Ordinal)
    {
        "type", "serializer", "recipeType", "recipe_type", "id", "group", "conditions", "fabric:load_conditions",
        "neoforge:conditions", "forge:conditions"
    };

    private static readonly HashSet<string> _stageKeys = new(StringComparer.Ordinal)
    {
        "stages", "inputs", "outputs", "note"
    };

    // ======================= 各家族 Build / Fill =======================

    private static JsonObject BuildCreateLike(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        root["ingredients"] = RecipeJson.Array(r.MachineInputs
            .Where(x => !x.IsEmpty).Select(x => (JsonNode?)RecipeJson.StackJson(x)));
        if (s.HasTime) root["processingTime"] = Math.Max(1, r.ProcessTime);
        if (s.HasHeat && !string.IsNullOrWhiteSpace(r.HeatRequirement))
            root["heatRequirement"] = r.HeatRequirement;
        if (s.HasFluid)
        {
            // fluid 只接受一个流体（物品或标签）＋ amount；缺了它模组加载会直接失败
            var fluid = new JsonObject();
            var id = (r.FluidItem ?? "").Trim();
            if (id.StartsWith('#')) fluid["tag"] = id.TrimStart('#');
            else if (id.Length > 0) fluid["item"] = id;
            if (r.FluidAmount > 0) fluid["amount"] = r.FluidAmount;
            root["fluid"] = fluid;
        }
        root["results"] = RecipeJson.Array(r.MachineOutputs
            .Where(o => !RecipeJson.IsAir(o.Item))
            .Select(o => (JsonNode?)RecipeJson.ResultJson(o, s.HasChance)));
        return root;
    }

    private static void FillCreateLike(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs = RecipeJson.ParseStacks(root["ingredients"] as JsonArray);
        r.MachineOutputs = RecipeJson.ParseResults(root["results"] as JsonArray);
        if (s.HasTime) r.ProcessTime = RecipeJson.GetInt(root, "processingTime", 200);
        if (s.HasHeat) r.HeatRequirement = RecipeJson.GetStr(root, "heatRequirement") ?? "";
        if (s.HasFluid)
        {
            if (root["fluid"] is JsonObject fluid)
            {
                var item = RecipeJson.GetStr(fluid, "item") ?? "";
                var tag = RecipeJson.GetStr(fluid, "tag") ?? "";
                r.FluidItem = item.Length > 0 ? item : tag.Length > 0 ? "#" + tag.TrimStart('#') : "";
                r.FluidAmount = RecipeJson.GetInt(fluid, "amount", 1000);
            }
            else
            {
                r.FluidItem = "";
                r.FluidAmount = 1000;
            }
        }
    }

    private static JsonObject BuildMekanism(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        var inputs = r.MachineInputs.Where(x => !x.IsEmpty).ToList();

        if (inputs.Count > 0)
        {
            var main = new JsonObject { ["ingredient"] = RecipeJson.StackJson(inputs[0], withCount: false) };
            if (inputs[0].Count != 1) main["count"] = Math.Max(1, inputs[0].Count);
            root["input"] = main;
        }
        if (inputs.Count > 1)
        {
            var extra = new JsonObject { ["ingredient"] = RecipeJson.StackJson(inputs[1], withCount: false) };
            if (inputs[1].Count != 1) extra["count"] = Math.Max(1, inputs[1].Count);
            root["extraInput"] = extra;
        }

        var firstOut = r.MachineOutputs.FirstOrDefault(o => !RecipeJson.IsAir(o.Item));
        if (firstOut != null) root["output"] = RecipeJson.ResultJson(firstOut, s.HasChance);
        return root;
    }

    private static void FillMekanism(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs.Clear();
        foreach (var key in new[] { "input", "extraInput" })
        {
            if (root[key] is not JsonObject obj) continue;
            var stack = RecipeJson.ParseStackNode(obj["ingredient"] ?? obj);
            if (stack.IsEmpty) continue;
            stack.Count = RecipeJson.GetInt(obj, "count", stack.Count);
            r.MachineInputs.Add(stack);
        }

        r.MachineOutputs.Clear();
        if (root["output"] is JsonObject outObj)
            r.MachineOutputs.Add(RecipeJson.ParseResultNode(outObj));
    }

    private static JsonObject BuildThermal(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        var first = r.MachineInputs.FirstOrDefault(x => !x.IsEmpty);
        if (first != null) root["ingredient"] = RecipeJson.StackJson(first, withCount: false);
        root["result"] = RecipeJson.Array(r.MachineOutputs
            .Where(o => !RecipeJson.IsAir(o.Item))
            .Select(o => (JsonNode?)RecipeJson.ResultJson(o, s.HasChance)));
        if (s.HasEnergy && r.EnergyPerTick > 0) root["energy"] = r.EnergyPerTick;
        return root;
    }

    private static void FillThermal(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs.Clear();
        if (root["ingredient"] != null)
        {
            var stack = RecipeJson.ParseStackNode(root["ingredient"]);
            if (!stack.IsEmpty) r.MachineInputs.Add(stack);
        }
        r.MachineOutputs = RecipeJson.ParseResults(root["result"] as JsonArray);
        if (s.HasEnergy) r.EnergyPerTick = RecipeJson.GetInt(root, "energy", 0);
    }

    private static JsonObject BuildCutting(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        root["ingredients"] = RecipeJson.Array(r.MachineInputs
            .Where(x => !x.IsEmpty).Select(x => (JsonNode?)RecipeJson.StackJson(x, withCount: false)));
        if (!string.IsNullOrWhiteSpace(r.ToolTag))
            root["tool"] = new JsonObject { ["tag"] = r.ToolTag.TrimStart('#') };
        root["result"] = RecipeJson.Array(r.MachineOutputs
            .Where(o => !RecipeJson.IsAir(o.Item))
            .Select(o => (JsonNode?)RecipeJson.ResultJson(o, s.HasChance)));
        return root;
    }

    private static void FillCutting(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs = RecipeJson.ParseStacks(root["ingredients"] as JsonArray);
        r.MachineOutputs = RecipeJson.ParseResults(root["result"] as JsonArray);
        r.ToolTag = root["tool"] is JsonObject tool ? (RecipeJson.GetStr(tool, "tag") ?? "") : "";
    }

    /// <summary>单一产物模板的取值：编辑区写 MachineOutputs，Result 只作兼容兜底。</summary>
    private static ResultSpec? MainOutput(RecipeDefinition r) =>
        r.MachineOutputs.FirstOrDefault(o => !RecipeJson.IsAir(o.Item));

    /// <summary>数量 &gt; 1 时展开成多条——Botania 的 ingredients 没有 count 字段。</summary>
    private static JsonArray ExpandItems(IEnumerable<RecipeStack> stacks)
    {
        var arr = new JsonArray();
        foreach (var stack in stacks.Where(x => !x.IsEmpty))
        {
            var node = RecipeJson.StackJson(stack, withCount: false);
            for (int i = 0; i < Math.Max(1, stack.Count); i++) arr.Add(node.DeepClone());
        }
        return arr;
    }

    private static JsonObject BuildBotaniaAltar(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        root["output"] = new JsonObject { ["item"] = MainOutput(r)?.Item ?? "minecraft:air" };
        root["mana"] = r.Mana;
        root["ingredients"] = ExpandItems(r.MachineInputs.Concat(r.RitualOfferings));
        return root;
    }

    private static void FillBotaniaAltar(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs = RecipeJson.ParseStacks(root["ingredients"] as JsonArray);
        r.RitualOfferings.Clear();
        r.Mana = RecipeJson.GetInt(root, "mana", 0);
        SetSingleOutput(r, root["output"]);
    }

    private static JsonObject BuildBotaniaApothecary(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        root["output"] = new JsonObject { ["item"] = MainOutput(r)?.Item ?? "minecraft:air" };
        root["ingredients"] = ExpandItems(r.MachineInputs.Concat(r.RitualOfferings));
        if (!string.IsNullOrWhiteSpace(r.ToolTag))
            root["reagent"] = new JsonObject { ["tag"] = r.ToolTag.TrimStart('#') };
        return root;
    }

    private static void FillBotaniaApothecary(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs = RecipeJson.ParseStacks(root["ingredients"] as JsonArray);
        r.RitualOfferings.Clear();
        r.ToolTag = root["reagent"] is JsonObject reagent ? (RecipeJson.GetStr(reagent, "tag") ?? "") : "";
        SetSingleOutput(r, root["output"]);
    }

    private static JsonObject BuildThaumcraft(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        if (!string.IsNullOrWhiteSpace(r.Research)) root["research"] = r.Research;

        var inputs = r.MachineInputs.Concat(r.RitualOfferings).Where(x => !x.IsEmpty).ToList();
        if (inputs.Count > 0) root["input"] = RecipeJson.StackJson(inputs[0], withCount: false);
        root["ingredients"] = RecipeJson.Array(inputs.Skip(1)
            .Select(x => (JsonNode?)RecipeJson.StackJson(x, withCount: false)));

        if (s.HasAspects && r.Aspects.Count > 0)
        {
            var aspects = new JsonObject();
            foreach (var (k, v) in r.Aspects) aspects[k] = v;
            root["aspects"] = aspects;
        }
        var main = MainOutput(r);
        root["result"] = new JsonObject
        {
            ["item"] = main?.Item ?? "minecraft:air",
            ["count"] = Math.Max(1, main?.Count ?? 1)
        };
        return root;
    }

    private static void FillThaumcraft(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs.Clear();
        r.RitualOfferings.Clear();
        if (root["input"] != null)
        {
            var main = RecipeJson.ParseStackNode(root["input"]);
            if (!main.IsEmpty) r.MachineInputs.Add(main);
        }
        r.MachineInputs.AddRange(RecipeJson.ParseStacks(root["ingredients"] as JsonArray));
        r.RitualOfferings.Clear();
        r.Research = RecipeJson.GetStr(root, "research") ?? "";
        r.Aspects.Clear();
        if (root["aspects"] is JsonObject aspects)
            foreach (var (k, v) in aspects)
                if (v is JsonValue jv && jv.TryGetValue<int>(out var num)) r.Aspects[k] = num;
        SetSingleOutput(r, root["result"]);
    }

    private static JsonObject BuildArsImbuement(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        var first = r.MachineInputs.Concat(r.RitualOfferings).FirstOrDefault(x => !x.IsEmpty);
        if (first != null) root["input"] = RecipeJson.StackJson(first, withCount: false);
        var main = MainOutput(r);
        root["output"] = new JsonObject
        {
            ["item"] = main?.Item ?? "minecraft:air",
            ["count"] = Math.Max(1, main?.Count ?? 1)
        };
        if (r.EnergyPerTick > 0) root["source"] = r.EnergyPerTick;
        return root;
    }

    private static void FillArsImbuement(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs.Clear();
        if (root["input"] != null)
        {
            var stack = RecipeJson.ParseStackNode(root["input"]);
            if (!stack.IsEmpty) r.MachineInputs.Add(stack);
        }
        SetSingleOutput(r, root["output"]);
        r.EnergyPerTick = RecipeJson.GetInt(root, "source", 0);
    }

    private static JsonObject BuildBloodAltar(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        var first = r.MachineInputs.Concat(r.RitualOfferings).FirstOrDefault(x => !x.IsEmpty);
        if (first != null) root["input"] = RecipeJson.StackJson(first, withCount: false);
        var main = MainOutput(r);
        root["output"] = new JsonObject
        {
            ["item"] = main?.Item ?? "minecraft:air",
            ["count"] = Math.Max(1, main?.Count ?? 1)
        };
        if (s.HasTier) root["upgradeLevel"] = Math.Max(1, r.RitualTier);
        if (s.HasBlood) root["blood"] = r.Blood;
        return root;
    }

    private static void FillBloodAltar(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.MachineInputs.Clear();
        if (root["input"] != null)
        {
            var stack = RecipeJson.ParseStackNode(root["input"]);
            if (!stack.IsEmpty) r.MachineInputs.Add(stack);
        }
        SetSingleOutput(r, root["output"]);
        r.RitualTier = RecipeJson.GetInt(root, "upgradeLevel", 1);
        r.Blood = RecipeJson.GetInt(root, "blood", 0);
    }

    /// <summary>单一产物模板回填：写入 MachineOutputs（编辑区数据源），Result 同步供列表显示。</summary>
    private static void SetSingleOutput(RecipeDefinition r, JsonNode? node)
    {
        r.MachineOutputs.Clear();
        if (node is JsonObject obj)
        {
            var result = RecipeJson.ParseResultNode(obj);
            if (!RecipeJson.IsAir(result.Item)) r.MachineOutputs.Add(result);
        }
        r.Result = r.MachineOutputs.FirstOrDefault() ?? new ResultSpec { Item = "" };
    }

    private static JsonObject BuildStages(ModRecipeSchema s, RecipeDefinition r)
    {
        var root = new JsonObject { ["type"] = s.Id };
        var stages = new JsonArray();
        foreach (var stage in r.Stages)
        {
            var obj = new JsonObject
            {
                ["inputs"] = RecipeJson.Array(stage.Inputs
                    .Where(x => !x.IsEmpty).Select(x => (JsonNode?)RecipeJson.StackJson(x))),
                ["outputs"] = RecipeJson.Array(stage.Outputs
                    .Where(o => !RecipeJson.IsAir(o.Item))
                    .Select(o => (JsonNode?)RecipeJson.ResultJson(o)))
            };
            if (!string.IsNullOrWhiteSpace(stage.Note)) obj["note"] = stage.Note;
            stages.Add(obj);
        }
        root["stages"] = stages;
        return root;
    }

    private static void FillStages(ModRecipeSchema s, RecipeDefinition r, JsonObject root)
    {
        r.Stages.Clear();
        if (root["stages"] is not JsonArray stages) return;
        foreach (var node in stages)
        {
            if (node is not JsonObject obj) continue;
            r.Stages.Add(new RecipeStage
            {
                Note = RecipeJson.GetStr(obj, "note") ?? "",
                Inputs = RecipeJson.ParseStacks(obj["inputs"] as JsonArray),
                Outputs = RecipeJson.ParseResults(obj["outputs"] as JsonArray)
            });
        }
        var first = r.Stages.SelectMany(x => x.Outputs).FirstOrDefault();
        r.Result = first ?? new ResultSpec { Item = "" };
    }

    /// <summary>schema 自己建模了哪些键（用于判定"未支持字段"）。</summary>
    private static readonly Dictionary<string, HashSet<string>> _knownKeyCache = new(StringComparer.Ordinal);

    internal static HashSet<string> KnownKeysOf(ModRecipeSchema s)
    {
        if (_knownKeyCache.TryGetValue(s.Id, out var cached)) return cached;

        var set = new HashSet<string>(StringComparer.Ordinal) { "type" };
        if (s.HasTime) set.Add("processingTime");
        if (s.HasHeat) set.Add("heatRequirement");
        if (s.HasFluid) set.Add("fluid");
        if (s.HasEnergy) { set.Add("energy"); set.Add("source"); }
        if (s.HasMana) set.Add("mana");
        if (s.HasBlood) set.Add("blood");
        if (s.HasTier) set.Add("upgradeLevel");
        if (s.HasResearch) set.Add("research");
        if (s.HasAspects) set.Add("aspects");
        if (s.HasTool) { set.Add("tool"); set.Add("reagent"); }
        if (s.HasStages) { foreach (var k in _stageKeys) set.Add(k); }

        switch (s.Id)
        {
            case "create:pressing":
            case "create:mixing":
            case "create:crushing":
            case "create:cutting":
            case "create:splashing":
            case "create:filling":
            case "create:deploying":
            case "farmersdelight:cutting":
                set.Add("ingredients"); set.Add("results"); set.Add("result");
                break;
            case "botania:runic_altar":
            case "botania:petal_apothecary":
                set.Add("ingredients"); set.Add("output");
                break;
            case "thaumcraft:infusion":
            case "thaumcraft:crucible":
                set.Add("input"); set.Add("ingredients"); set.Add("result");
                break;
            case "ars_nouveau:imbuement":
            case "bloodmagic:altar":
                set.Add("input"); set.Add("output");
                break;
            default:   // Mekanism / Thermal
                set.Add("input"); set.Add("extraInput"); set.Add("output");
                set.Add("ingredient"); set.Add("result");
                break;
        }

        _knownKeyCache[s.Id] = set;
        return set;
    }
}

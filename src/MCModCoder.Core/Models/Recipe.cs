using System.Text.Json.Serialization;

namespace MCModCoder.Core.Models;

public enum RecipeType
{
    CraftingShaped,      // minecraft:crafting_shaped
    CraftingShapeless,   // minecraft:crafting_shapeless
    Smelting,            // minecraft:smelting
    Blasting,            // minecraft:blasting
    Smoking,             // minecraft:smoking
    CampfireCooking,     // minecraft:campfire_cooking
    Stonecutting,        // minecraft:stonecutting
    Smithing,            // minecraft:smithing_transform
    Brewing,             // 自定义扩展（工作台导出为 mcmcoder:brewing）
    Machine,             // 模组机器处理配方（输入/输出/能量/时间，类型可自定义）
    Ritual,              // 模组魔法仪式配方（祭坛/供品/条件/多方块布局）
    Custom               // 任意模组配方：保留原始 JSON，仅做通用编辑
}

public static class RecipeTypeMap
{
    public static string ToJsonType(this RecipeType t) => t switch
    {
        RecipeType.CraftingShaped => "minecraft:crafting_shaped",
        RecipeType.CraftingShapeless => "minecraft:crafting_shapeless",
        RecipeType.Smelting => "minecraft:smelting",
        RecipeType.Blasting => "minecraft:blasting",
        RecipeType.Smoking => "minecraft:smoking",
        RecipeType.CampfireCooking => "minecraft:campfire_cooking",
        RecipeType.Stonecutting => "minecraft:stonecutting",
        RecipeType.Smithing => "minecraft:smithing_transform",
        RecipeType.Brewing => "mcmcoder:brewing",
        RecipeType.Machine => "mcmcoder:machine",
        RecipeType.Ritual => "mcmcoder:ritual",
        RecipeType.Custom => "mcmcoder:custom",
        _ => "minecraft:crafting_shaped"
    };

    public static RecipeType FromJsonType(string s) => s switch
    {
        "minecraft:crafting_shaped" => RecipeType.CraftingShaped,
        "minecraft:crafting_shapeless" => RecipeType.CraftingShapeless,
        "minecraft:smelting" => RecipeType.Smelting,
        "minecraft:blasting" => RecipeType.Blasting,
        "minecraft:smoking" => RecipeType.Smoking,
        "minecraft:campfire_cooking" => RecipeType.CampfireCooking,
        "minecraft:stonecutting" => RecipeType.Stonecutting,
        "minecraft:smithing_transform" or "minecraft:smithing" => RecipeType.Smithing,
        "mcmcoder:brewing" => RecipeType.Brewing,
        "mcmcoder:machine" => RecipeType.Machine,
        "mcmcoder:ritual" => RecipeType.Ritual,
        "mcmcoder:custom" => RecipeType.Custom,
        _ => RecipeType.Custom
    };

    public static string DisplayName(this RecipeType t) => t switch
    {
        RecipeType.CraftingShaped => "有序合成（合成台 3×3）",
        RecipeType.CraftingShapeless => "无序合成",
        RecipeType.Smelting => "熔炉冶炼",
        RecipeType.Blasting => "高炉冶炼",
        RecipeType.Smoking => "烟熏炉",
        RecipeType.CampfireCooking => "篝火烹饪",
        RecipeType.Stonecutting => "切石机",
        RecipeType.Smithing => "锻造台升级",
        RecipeType.Brewing => "酿造台",
        RecipeType.Machine => "模组机器处理",
        RecipeType.Ritual => "模组魔法仪式",
        RecipeType.Custom => "自定义/原样导入",
        _ => t.ToString()
    };

    public static bool IsCooking(this RecipeType t) =>
        t is RecipeType.Smelting or RecipeType.Blasting or RecipeType.Smoking or RecipeType.CampfireCooking;

    public static bool IsModded(this RecipeType t) =>
        t is RecipeType.Machine or RecipeType.Ritual or RecipeType.Custom;
}

/// <summary>配料（物品 ID 或标签）</summary>
public class IngredientSpec
{
    /// <summary>物品 ID，如 minecraft:iron_ingot</summary>
    public string? Item { get; set; }
    /// <summary>标签，如 #minecraft:planks（与 Item 二选一）</summary>
    public string? Tag { get; set; }

    [JsonIgnore]
    public string Display => Tag != null ? Tag : (Item ?? "air");

    public bool IsEmpty => string.IsNullOrEmpty(Item) && string.IsNullOrEmpty(Tag);

    public static IngredientSpec Parse(string text)
    {
        text = (text ?? "").Trim();
        if (text.StartsWith("#"))
            return new IngredientSpec { Tag = text };
        return new IngredientSpec { Item = string.IsNullOrWhiteSpace(text) || text == "air" ? "minecraft:air" : text };
    }

    public override string ToString() => Display;
}

/// <summary>产物</summary>
public class ResultSpec
{
    public string Item { get; set; } = "minecraft:stone";
    public int Count { get; set; } = 1;
    /// <summary>酿造台/药水产物的 NBT（可选）</summary>
    public string? Nbt { get; set; }
    /// <summary>输出概率（0-1，仅机器/仪式等多输出配方使用；1 表示必出）</summary>
    public double Chance { get; set; } = 1.0;
}

/// <summary>带数量的配料（模组机器/仪式用）</summary>
public class RecipeStack
{
    public string? Item { get; set; }
    public string? Tag { get; set; }
    public int Count { get; set; } = 1;

    [JsonIgnore]
    public string Display => (Tag != null ? Tag : Item ?? "air") + (Count == 1 ? "" : $" ×{Count}");

    public bool IsEmpty => string.IsNullOrEmpty(Item) && string.IsNullOrEmpty(Tag);

    /// <summary>解析 "minecraft:coal x2" / "#minecraft:planks 3" / "minecraft:coal ×2" 形式的文本</summary>
    public static RecipeStack Parse(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return new RecipeStack();
        int count = 1;
        // 只按空白/× 分列；不能按 'x' 拆，否则 minecraft:box 这类 ID 会被切断
        var parts = text.Replace('×', ' ').Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            // 数量可写成 "2"、"x2"、"X2"、、"*2"
            var tok = parts[^1].TrimStart('x', 'X', '*');
            if (int.TryParse(tok, out var n) && n > 0)
            {
                count = n;
                text = string.Join(' ', parts[..^1]).Trim();
            }
        }
        if (text.StartsWith('#')) return new RecipeStack { Tag = text, Count = count };
        return new RecipeStack { Item = text, Count = count };
    }

    public override string ToString() => Display;
}

/// <summary>多阶段合成中的一个阶段（Create 序列装配、分阶段仪式等）</summary>
public class RecipeStage
{
    public string Note { get; set; } = "";
    public List<RecipeStack> Inputs { get; set; } = new();
    public List<ResultSpec> Outputs { get; set; } = new();
}

/// <summary>配方定义（与 Minecraft 数据包 JSON 双向兼容）</summary>
public class RecipeDefinition
{
    /// <summary>配方 ID，如 mymod:iron_pickaxe</summary>
    public string Id { get; set; } = "";
    /// <summary>工作台内的分类名（便于管理/搜索）</summary>
    public string Category { get; set; } = "常规";
    public RecipeType Type { get; set; } = RecipeType.CraftingShaped;
    public string Description { get; set; } = "";

    // ---- 有序合成 ----
    public List<string> Pattern { get; set; } = new() { "   ", "   ", "   " };
    public Dictionary<string, IngredientSpec> Key { get; set; } = new();

    // ---- 无序合成（最多 9 项）----
    public List<IngredientSpec> ShapelessIngredients { get; set; } = new();

    // ---- 熔炼类 / 切石机 ----
    public IngredientSpec Ingredient { get; set; } = new();

    // ---- 锻造台 ----
    public IngredientSpec? Template { get; set; }
    public IngredientSpec? Base { get; set; }
    public IngredientSpec? Addition { get; set; }

    // ---- 酿造台 ----
    public IngredientSpec? BrewingBase { get; set; }

    // ---- 模组机器处理 ----
    /// <summary>输入材料（也是所有模组配方的唯一输入来源：编辑区、校验、导出都用它）</summary>
    public List<RecipeStack> MachineInputs { get; set; } = new();
    /// <summary>多产物（支持概率输出）</summary>
    public List<ResultSpec> MachineOutputs { get; set; } = new();
    /// <summary>每刻能量消耗（FE/t 等，按目标模组解释）</summary>
    public int EnergyPerTick { get; set; }
    public int ProcessTime { get; set; } = 200;

    // ---- 模组魔法仪式 ----
    /// <summary>祭坛等级（Blood Magic upgradeLevel 等）</summary>
    public int RitualTier { get; set; } = 1;
    /// <summary>旧版仪式供品字段：导出时与 MachineInputs 合并，仅为兼容早期工程文件</summary>
    public List<RecipeStack> RitualOfferings { get; set; } = new();

    // ---- 模组 schema 适配（取代此前"任意字段塞 ExtraJson 再合并"的做法）----
    /// <summary>
    /// 命中的模组配方 schema ID（= 目标模组的 recipe serializer ID，如 create:pressing）。
    /// 为空表示尚未选择适配器，这类配方不会被导出成"看似能用"的错误结构。
    /// </summary>
    public string SchemaId { get; set; } = "";
    /// <summary>Create 的加热要求："" / heated / superheated</summary>
    public string HeatRequirement { get; set; } = "";
    /// <summary>
    /// 注液/灌装类配方必需的流体（Create filling 的 fluid 字段）：物品或标签 ID。
    /// 留空时该配方不能被导出——Create 会因为缺少 fluid 直接拒绝加载。
    /// </summary>
    public string FluidItem { get; set; } = "";
    /// <summary>流体数量（mB，1000 = 1 桶；Create 默认 1000）</summary>
    public int FluidAmount { get; set; } = 1000;
    /// <summary>Botania 魔力消耗</summary>
    public int Mana { get; set; }
    /// <summary>血魔法 LP 消耗</summary>
    public int Blood { get; set; }
    /// <summary>神秘时代研究解锁键（如 BASE）</summary>
    public string Research { get; set; } = "";
    /// <summary>神秘时代要素需求（如 ignis=8）</summary>
    public Dictionary<string, int> Aspects { get; set; } = new();
    /// <summary>农夫乐事等「工具」字段的标签（如 #forge:tools/knives）</summary>
    public string ToolTag { get; set; } = "";
    /// <summary>多阶段合成的阶段列表</summary>
    public List<RecipeStage> Stages { get; set; } = new();
    /// <summary>
    /// 导入时遇到、但当前 schema 未建模的字段名。导出会丢失这些字段，
    /// 因此由校验器明确警告（而不是悄悄塞进 ExtraJson 再合并回去）。
    /// </summary>
    public List<string> UnsupportedKeys { get; set; } = new();

    // ---- 任意模组扩展字段（JSON 对象，**仅 Custom 类型**原样保留/导出）----
    public string? ExtraJson { get; set; }
    /// <summary>Custom 类型导出的原始 type，如 create:pressing / ars_nouveau:imbuement</summary>
    public string CustomType { get; set; } = "yourmod:custom_recipe";

    // ---- 产物 ----
    public ResultSpec Result { get; set; } = new();

    // ---- 烹饪参数 ----
    public int CookingTime { get; set; } = 200;   // 刻
    public double Experience { get; set; } = 0.1;

    public bool UsesGrid => Type is RecipeType.CraftingShaped or RecipeType.CraftingShapeless;
    public bool UsesSingleIngredient => Type.IsCooking() || Type == RecipeType.Stonecutting;
}

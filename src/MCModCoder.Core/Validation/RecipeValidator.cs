using System.Text.RegularExpressions;
using MCModCoder.Core.Models;
using MCModCoder.Core.Serialization;

namespace MCModCoder.Core.Validation;

public enum IssueSeverity { Error, Warning, Info }

public class ValidationIssue
{
    public IssueSeverity Severity { get; set; }
    public string Message { get; set; } = "";
    public string Suggestion { get; set; } = "";
}

/// <summary>配方验证器：检测无效配置并给出修正建议</summary>
public static partial class RecipeValidator
{
    [GeneratedRegex(@"^[a-z0-9_.\-]+:[a-z0-9_/.\-]+$")]
    private static partial Regex IdRegex();

    public static List<ValidationIssue> Validate(RecipeDefinition r)
    {
        var issues = new List<ValidationIssue>();
        void Err(string m, string s) => issues.Add(new ValidationIssue { Severity = IssueSeverity.Error, Message = m, Suggestion = s });
        void Warn(string m, string s) => issues.Add(new ValidationIssue { Severity = IssueSeverity.Warning, Message = m, Suggestion = s });
        void Info(string m, string s) => issues.Add(new ValidationIssue { Severity = IssueSeverity.Info, Message = m, Suggestion = s });

        // 通用：ID 检查
        if (string.IsNullOrWhiteSpace(r.Id))
            Err("配方 ID 为空。", "请填写形如 mymod:my_recipe 的命名空间 ID。");
        else if (!r.Id.Contains(':'))
            Warn($"配方 ID \"{r.Id}\" 缺少命名空间前缀。", "建议改为 mymod:" + r.Id.ToLowerInvariant() + "，避免与原版配方冲突。");
        else if (!IdRegex().IsMatch(r.Id))
            Err($"配方 ID \"{r.Id}\" 含非法字符。", "ID 只能使用小写字母、数字、下划线、点、横线和斜杠。");

        // 通用：产物检查（机器/仪式/Custom 各自有专门规则）
        if (!r.Type.IsModded())
        {
            if (string.IsNullOrEmpty(r.Result.Item) || r.Result.Item == "minecraft:air")
                Err("产物（result）为空。", "请在产物栏选择或输入有效物品 ID，如 minecraft:diamond_sword。");
            else if (!IdRegex().IsMatch(r.Result.Item))
                Warn($"产物 ID \"{r.Result.Item}\" 格式异常。", "产物 ID 应形如 命名空间:路径（全小写）。");
            if (r.Result.Count < 1)
                Err("产物数量小于 1。", "产物数量至少为 1。");
            else if (r.Result.Count > 64 && r.Type != RecipeType.Stonecutting)
                Warn($"产物数量 {r.Result.Count} 超过一组（64）。", "超过 64 的数量在游戏中可能出现异常，建议 ≤ 64。");
        }

        switch (r.Type)
        {
            case RecipeType.CraftingShaped:
            {
                if (r.Pattern.Count == 0 || r.Pattern.All(p => string.IsNullOrWhiteSpace(p)))
                {
                    Err("有序合成的图案（pattern）为空。", "请在 3×3 网格中放置材料，或改用无序合成。");
                    break;
                }
                var usedChars = r.Pattern.SelectMany(p => p).Where(c => c != ' ').Select(c => c.ToString()).ToHashSet();
                foreach (var ch in usedChars)
                    if (!r.Key.ContainsKey(ch))
                        Err($"图案中使用的字符 '{ch}' 未在 key 中定义。", $"请在键位表中为 '{ch}' 指定对应材料。");
                foreach (var ch in r.Key.Keys)
                    if (!usedChars.Contains(ch))
                        Warn($"key 中的字符 '{ch}' 未被图案使用。", $"删除 '{ch}' 的键位定义，或修改图案使用它。");
                if (!r.Pattern.Any(p => p.Trim().Length > 0))
                    Info("图案全部为空格。", "这等同于空配方，请至少放置一个材料。");
                int rowLen = r.Pattern[0].Length;
                if (r.Pattern.Any(p => p.Length != rowLen))
                    Err("图案各行长度不一致。", "每行（含尾部空格）长度必须相同，可用空格补齐。");
                if (r.Pattern.Count > 3)
                    Err("图案超过 3 行。", "合成台配方最多 3×3。");
                if (!usedChars.Any())
                    Err("未使用任何材料。", "请在网格中放置至少一个材料。");
                break;
            }
            case RecipeType.CraftingShapeless:
            {
                var list = r.ShapelessIngredients.Where(i => !i.IsEmpty).ToList();
                if (list.Count == 0)
                    Err("无序合成未放置任何材料。", "请添加 1-9 个材料。");
                else if (list.Count > 9)
                    Err($"无序合成材料数量 {list.Count} 超过上限 9。", "无序合成最多支持 9 个材料。");
                if (list.Count == 1)
                    Info("只有一个材料。", "单材料合成同样合法，但请确认这不是你想要的切石/熔炼配方。");
                break;
            }
            case RecipeType.Smelting or RecipeType.Blasting or RecipeType.Smoking or RecipeType.CampfireCooking:
            {
                if (r.Ingredient.IsEmpty)
                    Err("未设置输入材料（ingredient）。", "请在输入栏选择被冶炼的物品，如 minecraft:iron_ore。");
                if (r.Type == RecipeType.Smelting && r.CookingTime != 200)
                    Info($"熔炉 cookingtime={r.CookingTime}（原版默认 200）。", "修改烧炼时间可能影响燃料效率平衡。");
                if (r.Type == RecipeType.Blasting && r.CookingTime == 200)
                    Info("高炉默认耗时为 100 刻。", "当前仍为熔炉默认值 200，若想保留高炉快速冶炼特性建议设为 100。");
                break;
            }
            case RecipeType.Stonecutting:
            {
                if (r.Ingredient.IsEmpty)
                    Err("切石机配方缺少输入材料。", "请在输入栏放置石类材料。");
                if (r.Result.Count > 1 && !IdRegex().IsMatch(r.Result.Item))
                    Info("切石机产物数量可 >1，但产物 ID 仍需合法。", "");
                break;
            }
            case RecipeType.Smithing:
            {
                if (r.Base == null || r.Base.IsEmpty)
                    Err("锻造台配方缺少基础物品（base）。", "例如 minecraft:diamond_pickaxe。");
                if (r.Addition == null || r.Addition.IsEmpty)
                    Err("锻造台配方缺少附加材料（addition）。", "例如 minecraft:netherite_ingot。");
                if (r.Template == null || r.Template.IsEmpty)
                    Warn("未设置锻造模板（template）。", "1.20+ 的 smithing_transform 配方建议提供 template，如 minecraft:netherite_upgrade_smithing_template。");
                break;
            }
            case RecipeType.Brewing:
            {
                if (r.Ingredient.IsEmpty)
                    Err("酿造台配方缺少酿造材料（ingredient）。", "例如 minecraft:nether_wart。");
                if (r.BrewingBase == null || r.BrewingBase.IsEmpty)
                    Warn("未设置底酒（base）。", "酿造台通常以水瓶/粗制药水为基底，如 minecraft:potion。");
                break;
            }
            case RecipeType.Machine:
                ValidateModded(RecipeType.Machine);
                break;

            case RecipeType.Ritual:
                ValidateModded(RecipeType.Ritual);
                break;

            case RecipeType.Custom:
            {
                if (!IdRegex().IsMatch(r.CustomType))
                    Err($"自定义 type \"{r.CustomType}\" 不合法。",
                        "应为 命名空间:路径，如 ars_nouveau:imbuement / create:pressing。");
                else if (r.CustomType.StartsWith("yourmod:"))
                    Warn("自定义 type 仍为占位值。", "请替换为目标模组真实的 recipe type ID。");

                if (!string.IsNullOrWhiteSpace(r.ExtraJson))
                {
                    if (!IsValidJsonObject(r.ExtraJson, out var jsonErr))
                        Err("配方 JSON 不是合法对象。", "解析错误：" + jsonErr);
                    else
                        Info("该配方以原始 JSON 原样导出。", "自定义类型不做任何字段改写，模组私有字段全部保留。");
                }
                else
                {
                    Warn("未提供配方 JSON。", "选「自定义」时必须填入完整配方 JSON，否则导出结果缺字段、模组不会加载。");
                }
                break;
            }
        }

        // ---- 模组配方：必须命中真实 schema，不再用「通用结构 + ExtraJson 合并」兜底 ----
        void ValidateModded(RecipeType kind)
        {
            if (string.IsNullOrWhiteSpace(r.SchemaId))
            {
                Err("未选择模组配方模板。",
                    kind == RecipeType.Machine
                        ? "在上方「配方模板」里选择目标模组的配方类型（如 Create 压板 create:pressing）；通用结构写出去模组不认。"
                        : "在上方「配方模板」里选择目标模组的仪式类型（如 Botania 符文祭坛 botania:runic_altar）。");
                return;
            }

            var schema = ModRecipeSchemas.Find(r.SchemaId);
            if (schema == null)
            {
                Err($"内置列表里没有模板 \"{r.SchemaId}\"。",
                    "请从模板下拉重新选择；若目标模组尚未支持，改用「自定义」类型原样保存 JSON。");
                return;
            }
            if (schema.Kind != kind)
                Err($"模板 {schema.Id} 属于「{schema.Kind.DisplayName()}」，与当前配方类型不一致。",
                    "保持配方类型与模板同类，或换一个匹配的模板。");

            var inputs = EffectiveInputs(schema, r);
            foreach (var i in inputs)
            {
                var id = i.Tag ?? i.Item ?? "";
                // 标签以 '#' 开头：用 TrimStart 取裸 ID，避免 Tag 为空串时 id[1..] 抛越界异常
                // （Tag=""/Item="x" 这种"两个字段都被赋值"的状态经 JSON 反序列化后会出现，IsEmpty 过滤不掉）
                var bare = i.Tag != null ? id.TrimStart('#') : id;
                if (!IdRegex().IsMatch(bare))
                    Err($"材料 \"{id}\" 格式不合法。", "物品/标签 ID 应形如 命名空间:路径。");
                if (i.Count < 1)
                    Err($"材料 \"{id}\" 数量小于 1。", "请把数量设为 ≥ 1。");
                else if (i.Count > 64)
                    Warn($"材料 \"{id}\" 数量 {i.Count} 超过一组。", "单槽超过 64 的物品在多数机器中会被拒绝。");
            }
            CheckInputCount(schema.Id, inputs.Count);

            if (!schema.HasStages)
            {
                // MachineOutputs 是模组配方唯一的产物来源（Result 只是显示镜像，不作为兜底）
                var outputs = r.MachineOutputs.Where(o => !RecipeJson.IsAir(o.Item)).ToList();

                if (outputs.Count == 0)
                    Err("该模板没有任何产物。", $"「{schema.Mod} · {schema.Name}」必须至少产出 1 个物品。");
                foreach (var o in outputs)
                {
                    if (!IdRegex().IsMatch(o.Item))
                        Err($"产物 \"{o.Item}\" 格式不合法。", "应形如 命名空间:路径（全小写）。");
                    if (o.Count < 1)
                        Err($"产物 \"{o.Item}\" 数量小于 1。", "产物数量至少为 1。");
                    if (schema.HasChance)
                    {
                        if (o.Chance is <= 0 or > 1)
                            Err($"产物 \"{o.Item}\" 的概率 {o.Chance} 不在 (0,1] 区间。", "必出请填 1，概率产出填 0.01~0.99。");
                        else if (o.Chance < 1)
                            Info($"产物 \"{o.Item}\" 为概率产出（{o.Chance:P0}）。", "该模板支持 chance 字段。");
                    }
                    else if (o.Chance < 1)
                        Warn($"模板 \"{schema.Id}\" 不支持概率产出。", $"产物 \"{o.Item}\" 的概率会被忽略，请改为 1。");
                }
            }
            else
            {
                if (r.Stages.Count == 0)
                    Err("多阶段配方没有任何阶段。", "请至少添加 1 个阶段，并为每个阶段填写输入与产出。");
                for (int i = 0; i < r.Stages.Count; i++)
                {
                    var st = r.Stages[i];
                    if (st.Inputs.All(x => x.IsEmpty) && st.Outputs.All(o => RecipeJson.IsAir(o.Item)))
                        Err($"第 {i + 1} 阶段既没有输入也没有产出。", "删除该阶段，或补齐材料与产物。");
                    if (st.Outputs.All(o => RecipeJson.IsAir(o.Item)))
                        Warn($"第 {i + 1} 阶段没有产出。", "中间阶段通常也需要产出，否则链条会断开。");
                }
            }

            if (schema.HasTime && r.ProcessTime <= 0)
                Err($"处理时间为 {r.ProcessTime} 刻。", "处理时间必须 > 0；20 刻 = 1 秒。");
            if (schema.HasEnergy && r.EnergyPerTick < 0)
                Err($"能量为负数（{r.EnergyPerTick}）。", "能量应为 ≥ 0 的整数。");
            if (schema.HasHeat && r.HeatRequirement is not ("heated" or "superheated"))
                Warn($"模板 \"{schema.Id}\" 的加热要求写成了 \"{r.HeatRequirement}\"。", "只能填 heated 或 superheated；留空表示不需要加热。");
            if (schema.HasFluid)
            {
                var fluid = (r.FluidItem ?? "").Trim();
                if (fluid.Length == 0)
                    Err($"模板 \"{schema.Id}\" 需要流体（fluid），但未填写。",
                        "注液/灌装配方必须指定流体（如 water 或 #forge:water），否则模组会直接拒绝加载该配方。");
                else if (!IdRegex().IsMatch(fluid.StartsWith('#') ? fluid[1..] : fluid))
                    Err($"流体 \"{fluid}\" 格式不合法。", "流体/标签 ID 应形如 minecraft:water 或 #forge:water。");
                if (r.FluidAmount <= 0)
                    Warn($"流体数量为 {r.FluidAmount}。", "数量单位为 mB，常见值 1000（1 桶）；0 通常会被模组视为无效配方。");
            }
            if (schema.HasMana && r.Mana <= 0)
                Warn("魔力消耗为 0。", "符文祭坛的 mana 字段通常为一个正整数，0 可能导致祭坛拒绝执行。");
            if (schema.HasBlood && r.Blood <= 0)
                Warn("LP 消耗为 0。", "血之祭坛通常需要正整数 blood 值。");
            if (schema.HasTier && r.RitualTier < 1)
                Err($"祭坛等级为 {r.RitualTier}。", "等级从 1 开始。");
            if (schema.HasAspects && r.Aspects.Count == 0)
                Warn("未填写要素需求（aspects）。", "神秘时代注魔必须给出至少一种要素，如 ignis=8。");
            if (schema.HasResearch && string.IsNullOrWhiteSpace(r.Research))
                Info("未设置 research。", "留空表示无需研究解锁；需要前置研究时填研究键，如 BASE。");
            if (schema.HasTool && string.IsNullOrWhiteSpace(r.ToolTag))
                Warn("未设置工具/催化剂标签。", "该模板的 tool/reagent 字段为核心字段，留空会导致配方无法匹配。");

            if (r.UnsupportedKeys.Count > 0)
                Warn($"该配方包含 {r.UnsupportedKeys.Count} 个「{schema.Id}」未建模的字段：{string.Join(", ", r.UnsupportedKeys)}。",
                    "这些字段导出时会丢失；若必须原样保留，请改用「自定义」类型。");
        }

        /// <summary>
        /// 校验用的材料集合必须与导出器实际读取的字段一致：
        /// 机器类 schema 只读 MachineInputs，仪式类才把旧字段 RitualOfferings 一并合并。
        /// 此前一律合并，会让 create:deploying「恰好 2 项」这类校验通过、实际只导出 1 项。
        /// </summary>
        static List<RecipeStack> EffectiveInputs(ModRecipeSchema schema, RecipeDefinition recipe)
        {
            var source = schema.Kind == RecipeType.Machine
                ? recipe.MachineInputs
                : recipe.MachineInputs.Concat(recipe.RitualOfferings);
            return source.Where(x => !x.IsEmpty).ToList();
        }

        void CheckInputCount(string schemaId, int count)
        {
            switch (schemaId)
            {
                case "create:pressing":
                case "botania:runic_altar":
                case "botania:petal_apothecary":
                    if (count == 0) Err("该模板需要材料。", "请至少添加一项材料。");
                    break;
                case "create:deploying":
                case "mekanism:combining":
                    if (count != 2)
                        Err($"模板 \"{schemaId}\" 需要恰好 2 项输入，当前 {count} 项。", "例如：被加工物 + 手持物 / 主输入 + 附加输入。");
                    break;
                default:
                    if (count == 0) Err("该模板需要材料。", "请至少添加一项材料。");
                    break;
            }
        }

        return issues;
    }

    /// <summary>校验一段文本是否为合法的 JSON 对象（不以数组/标量作为扩展字段）</summary>
    private static bool IsValidJsonObject(string text, out string error)
    {
        error = "";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                error = "根节点必须是 JSON 对象（以 { 开头），不能是数组或单个值。";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>批量验证并汇总（ID 为空或重复时自动去重并编号，不再抛出异常）</summary>
    public static Dictionary<string, List<ValidationIssue>> ValidateAll(IEnumerable<RecipeDefinition> recipes)
    {
        var result = new Dictionary<string, List<ValidationIssue>>(StringComparer.Ordinal);
        foreach (var r in recipes)
        {
            var issues = Validate(r);
            var key = string.IsNullOrWhiteSpace(r.Id) ? "(未命名)" : r.Id;
            if (result.TryAdd(key, issues)) continue;
            int n = 2;
            while (!result.TryAdd($"{key}#{n}", issues)) n++;
        }
        return result;
    }
}

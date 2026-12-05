using System.Text.Json;
using System.Text.Json.Nodes;
using MCModCoder.Core.Models;
using static MCModCoder.Core.Serialization.RecipeJson;

namespace MCModCoder.Core.Serialization;

/// <summary>配方 ↔ Minecraft 数据包 JSON 双向序列化</summary>
public static class RecipeJsonSerializer
{
    // JsonNode.ToJsonString 在 .NET 8 要求 options 显式提供 TypeInfoResolver，
    // 否则首次使用后 options 被标记只读会抛 InvalidOperationException（导致配方导出崩溃）。
    private static readonly JsonSerializerOptions Indent = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    /// <summary>
    /// 导出为 Minecraft 数据包格式 JSON（机器/仪式/自定义模组配方同样适用）。
    /// 机器/仪式必须命中真实的模组 schema；命中不了时返回 <c>null</c>——
    /// 宁可明确失败，也不生成"看着像配方、实际模组不认"的假结构。
    /// </summary>
    public static string? ToDatapackJson(RecipeDefinition r)
    {
        // 自定义类型：原样输出用户编辑过的完整 JSON，避免丢掉模组私有字段
        if (r.Type == RecipeType.Custom)
        {
            var raw = TryParseObject(r.ExtraJson);
            if (raw != null)
            {
                if (!raw.ContainsKey("type") && !string.IsNullOrWhiteSpace(r.CustomType))
                    raw["type"] = r.CustomType;
                return raw.ToJsonString(Indent);
            }
            var fallback = new JsonObject
            {
                ["type"] = string.IsNullOrWhiteSpace(r.CustomType) ? "yourmod:custom_recipe" : r.CustomType
            };
            if (!IsAir(r.Result.Item)) fallback["result"] = ResultJson(r.Result);
            return fallback.ToJsonString(Indent);
        }

        // 机器 / 仪式：交给模组 schema 适配器，字段完全由目标模组决定
        if (r.Type.IsModded())
        {
            var built = ModRecipeSchemas.Build(r);
            return built?.ToJsonString(Indent);
        }

        var root = new JsonObject { ["type"] = r.Type.ToJsonType() };

        switch (r.Type)
        {
            case RecipeType.CraftingShaped:
            {
                var pattern = new JsonArray();
                foreach (var row in r.Pattern) pattern.Add(row);
                root["pattern"] = pattern;
                var key = new JsonObject();
                foreach (var (ch, ing) in r.Key)
                    key[ch] = IngJson(ing);
                root["key"] = key;
                break;
            }
            case RecipeType.CraftingShapeless:
            {
                var arr = new JsonArray();
                foreach (var ing in r.ShapelessIngredients.Where(i => !i.IsEmpty))
                    arr.Add(IngJson(ing));
                root["ingredients"] = arr;
                break;
            }
            case RecipeType.Smelting or RecipeType.Blasting or RecipeType.Smoking or RecipeType.CampfireCooking:
            {
                root["ingredient"] = IngJson(r.Ingredient);
                root["cookingtime"] = r.CookingTime;
                root["experience"] = r.Experience;
                break;
            }
            case RecipeType.Stonecutting:
            {
                root["ingredient"] = IngJson(r.Ingredient);
                root["count"] = Math.Max(1, r.Result.Count);
                root["result"] = r.Result.Item;
                return root.ToJsonString(Indent);
            }
            case RecipeType.Smithing:
            {
                if (r.Template != null) root["template"] = IngJson(r.Template);
                root["base"] = IngJson(r.Base ?? new IngredientSpec());
                root["addition"] = IngJson(r.Addition ?? new IngredientSpec());
                break;
            }
            case RecipeType.Brewing:
            {
                root["ingredient"] = IngJson(r.Ingredient);
                if (r.BrewingBase != null) root["base"] = IngJson(r.BrewingBase);
                root["brewing_time"] = r.CookingTime;
                break;
            }
        }

        if (!IsAir(r.Result.Item))
            root["result"] = ResultJson(r.Result);

        return root.ToJsonString(Indent);
    }

    /// <summary>从 JSON（数据包或工作台格式）解析配方</summary>
    public static RecipeDefinition? FromJson(string id, string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var node = JsonNode.Parse(json);
            if (node is not JsonObject root) return null;
            var r = new RecipeDefinition { Id = id };
            var typeStr = GetStr(root, "type") ?? "minecraft:crafting_shaped";

            // 1) 已知模组：走该模组的精确 schema，字段一一对应
            var schema = ModRecipeSchemas.Match(typeStr, root);
            if (schema != null)
            {
                r.Type = schema.Kind;
                r.SchemaId = schema.Id;
                ModRecipeSchemas.Fill(schema, r, root);
                r.CookingTime = GetInt(root, "cookingtime", 200);
                r.Experience = GetDouble(root, "experience", 0.1);
                return r;
            }

            // 2) 本工具自己的占位类型（历史文件）：保留类型，等待用户选 schema
            var mapped = RecipeTypeMap.FromJsonType(typeStr);
            if (mapped is RecipeType.Machine or RecipeType.Ritual)
            {
                r.Type = mapped;
                r.SchemaId = "";
                r.MachineInputs = ParseStacks(root["ingredients"] as JsonArray ?? root["inputs"] as JsonArray);
                r.MachineOutputs = ParseResults(root["results"] as JsonArray ?? root["outputs"] as JsonArray);
                if (r.MachineOutputs.Count == 0 && root["result"] != null)
                    r.MachineOutputs.Add(ParseResultNode(root["result"]));
                r.Result = r.MachineOutputs.FirstOrDefault() ?? new ResultSpec();
                r.ExtraJson = root.ToJsonString(Indent);
                return r;
            }

            // 3) 完全未知的模组配方：不做"强转 3×3"，也不塞进机器结构，
            //    明确存为「自定义」并原样保留整份 JSON，再由用户决定映射到哪个 schema。
            if (mapped == RecipeType.Custom)
            {
                r.Type = RecipeType.Custom;
                r.CustomType = typeStr;
                r.ExtraJson = root.ToJsonString(Indent);
                var res0 = root["result"] ?? root["output"];
                if (res0 is JsonObject) r.Result = ParseResultNode(res0);
                return r;
            }

            // 4) 原版配方
            r.Type = mapped;
            if (root["pattern"] is JsonArray pat)
            {
                r.Pattern = pat.Select(p =>
                {
                    if (p is JsonValue v && v.TryGetValue<string>(out var s)) return s;
                    return "   ";
                }).ToList();
                while (r.Pattern.Count < 3) r.Pattern.Add("   ");
                r.Pattern = r.Pattern.Take(3).ToList();
                r.Pattern = r.Pattern.Select(s => s.PadRight(3)).Select(s => s.Length > 3 ? s[..3] : s).ToList();
            }
            if (root["key"] is JsonObject keyObj)
            {
                r.Key.Clear();
                foreach (var (ch, v) in keyObj)
                    if (!string.IsNullOrEmpty(ch) && ch.Length == 1)   // 忽略多字符键（无法对应图案字符）
                        r.Key[ch] = ParseIng(v);
            }

            if (root["ingredients"] is JsonArray ingArr)
            {
                r.ShapelessIngredients.Clear();
                foreach (var it in ingArr)
                {
                    var ing = ParseIng(it);
                    if (!ing.IsEmpty) r.ShapelessIngredients.Add(ing);
                }
            }
            if (root["ingredient"] != null) r.Ingredient = ParseIng(root["ingredient"]);
            if (root["base"] != null)
            {
                if (r.Type == RecipeType.Brewing) r.BrewingBase = ParseIng(root["base"]);
                else r.Base = ParseIng(root["base"]);
            }
            if (root["addition"] != null) r.Addition = ParseIng(root["addition"]);
            if (root["template"] != null) r.Template = ParseIng(root["template"]);

            var res = root["result"];
            if (res is JsonObject)
                r.Result = ParseResultNode(res);
            else if (res is JsonValue resValue && resValue.TryGetValue<string>(out var resId))
            {
                r.Result.Item = resId;
                r.Result.Count = GetInt(root, "count", 1);
            }
            else if (r.Type == RecipeType.Stonecutting && res != null)
            {
                r.Result.Item = GetStr(root, "result") ?? "minecraft:stone";
                r.Result.Count = GetInt(root, "count", 1);
            }

            r.CookingTime = root["cookingtime"] != null ? GetInt(root, "cookingtime", 200)
                          : root["brewing_time"] != null ? GetInt(root, "brewing_time", 200) : 200;
            r.Experience = GetDouble(root, "experience", 0.1);
            return r;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 数据包配方目录名：1.21（数据包格式 48）起由 recipes 更名为 recipe，其余版本仍用 recipes。
    /// </summary>
    public static string FolderName(int dataPackFormat) => dataPackFormat >= 48 ? "recipe" : "recipes";

    /// <summary>批量导出（跳过无法生成 JSON 的配方，如未选 schema 的机器/仪式）</summary>
    public static List<string> ExportToDatapack(IEnumerable<RecipeDefinition> recipes, string datapackRoot,
        string nameSpace, int packFormat, out List<string> skipped)
        => ExportCore(recipes, datapackRoot, nameSpace, packFormat, out skipped);

    /// <summary>批量导出到数据包目录结构 data/&lt;ns&gt;/recipe(s)/&lt;path&gt;.json（路径净化防穿越 + 重名自动编号）</summary>
    public static List<string> ExportToDatapack(IEnumerable<RecipeDefinition> recipes, string datapackRoot,
        string nameSpace, int packFormat = 15)
        => ExportCore(recipes, datapackRoot, nameSpace, packFormat, out _);

    private static List<string> ExportCore(IEnumerable<RecipeDefinition> recipes, string datapackRoot,
        string nameSpace, int packFormat, out List<string> skipped)
    {
        skipped = new List<string>();
        var written = new List<string>();
        // 命名空间作为目录名，净化非法字符
        nameSpace = SanitizeSegment(string.IsNullOrWhiteSpace(nameSpace) ? "mymod" : nameSpace);
        var recipeDir = Path.Combine(datapackRoot, "data", nameSpace, FolderName(packFormat));
        Directory.CreateDirectory(recipeDir);
        var recipeDirFull = Path.GetFullPath(recipeDir);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in recipes)
        {
            var text = ToDatapackJson(r);
            if (text == null) { skipped.Add(string.IsNullOrWhiteSpace(r.Id) ? "(未命名)" : r.Id); continue; }

            var raw = r.Id.Contains(':') ? r.Id.Split(':', 2)[1] : r.Id;
            var path = SanitizeRelPath(raw);
            if (path.Length == 0) path = "unnamed";
            var baseName = path;
            int n = 2;
            while (!usedNames.Add(path)) path = $"{baseName}_{n++}";
            var file = Path.GetFullPath(Path.Combine(recipeDir, path + ".json"));
            // 防路径穿越：目标必须位于配方目录内
            if (!file.StartsWith(recipeDirFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;
            File.WriteAllText(file, text);
            written.Add(file);
        }
        var meta = Path.Combine(datapackRoot, "pack.mcmeta");
        File.WriteAllText(meta,
            $$"""{ "pack": { "pack_format": {{packFormat}}, "description": "由MC模组代码工作台生成的配方数据包" } }""");
        written.Add(meta);
        return written;
    }

    private static string SanitizeSegment(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        // 去首尾点：命名空间 ".." / "." 会把目录拼到数据包之外，且 MC 命名空间本身也不允许
        var r = new string(s.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
        return r.Length == 0 ? "mymod" : r;
    }

    /// <summary>净化相对路径：按 / 分段，剔除 . / .. 与非法字符，防止写出目标目录之外</summary>
    private static string SanitizeRelPath(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var parts = (s ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sb = new System.Text.StringBuilder();
        foreach (var p in parts)
        {
            if (p is "." or "..") continue;
            if (sb.Length > 0) sb.Append('/');
            foreach (var c in p) sb.Append(invalid.Contains(c) ? '_' : c);
        }
        return sb.ToString();
    }
}

using System.Text.Json.Nodes;
using MCModCoder.Core.Models;

namespace MCModCoder.Core.Serialization;

/// <summary>
/// 配方 JSON 读写的原子helper：物品栈、产物、配料、容错取值。
/// 序列化器与模组 schema 适配器共用同一套实现，避免两处各写一份导致导出/导入不对称。
/// </summary>
internal static class RecipeJson
{
    public static bool IsAir(string? item) =>
        string.IsNullOrEmpty(item) || item == "minecraft:air";

    public static JsonObject? TryParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch { return null; }
    }

    /// <summary>
    /// { "item": ... } / { "tag": ... }（+ 可选 count）。
    /// 内部模型统一把标签存成 "#namespace:path"（便于 UI 区分物品与标签），
    /// 但 MC 数据包与各模组 schema 的 "tag" 字段只接受不带 # 的资源位置，
    /// 因此导出时必须剥掉前缀——否则写出的配方在游戏里匹配不到任何物品。
    /// </summary>
    public static JsonObject StackJson(RecipeStack stack, bool withCount = true)
    {
        var obj = new JsonObject();
        if (!string.IsNullOrEmpty(stack.Tag)) obj["tag"] = stack.Tag.TrimStart('#');
        else obj["item"] = stack.Item ?? "minecraft:air";
        if (withCount && stack.Count != 1) obj["count"] = Math.Max(1, stack.Count);
        return obj;
    }

    /// <summary>{ "item": ..., "count"?, "nbt"?, "chance"? }</summary>
    public static JsonObject ResultJson(ResultSpec result, bool withChance = true)
    {
        var obj = new JsonObject { ["item"] = result.Item };
        if (result.Count != 1) obj["count"] = Math.Max(1, result.Count);
        if (!string.IsNullOrEmpty(result.Nbt)) obj["nbt"] = result.Nbt;
        if (withChance && result.Chance < 1.0) obj["chance"] = Math.Clamp(result.Chance, 0.0, 1.0);
        return obj;
    }

    /// <summary>原版配料：tag 用字符串（带 # 或不带），否则 { "item": ... }</summary>
    public static JsonNode IngJson(IngredientSpec ing, bool tagAsObject = true)
    {
        if (!string.IsNullOrEmpty(ing.Tag))
            return tagAsObject ? new JsonObject { ["tag"] = ing.Tag.TrimStart('#') } : ing.Tag;
        return ing.Item ?? "minecraft:air";
    }

    public static List<RecipeStack> ParseStacks(JsonArray? arr)
    {
        var list = new List<RecipeStack>();
        if (arr == null) return list;
        foreach (var node in arr)
        {
            var stack = ParseStackNode(node);
            if (!stack.IsEmpty) list.Add(stack);
        }
        return list;
    }

    public static RecipeStack ParseStackNode(JsonNode? n)
    {
        if (n == null) return new RecipeStack();
        if (n is JsonArray arr) return ParseStackNode(arr.FirstOrDefault());
        if (n is JsonObject obj)
        {
            var item = GetStr(obj, "item");
            var tag = GetStr(obj, "tag");
            return new RecipeStack
            {
                Item = string.IsNullOrEmpty(item) ? null : item,
                Tag = string.IsNullOrEmpty(tag) ? null : (tag.StartsWith('#') ? tag : "#" + tag),
                Count = Math.Max(1, GetInt(obj, "count", 1))
            };
        }
        try { return RecipeStack.Parse(n.GetValue<string>()); }
        catch { return new RecipeStack(); }
    }

    public static List<ResultSpec> ParseResults(JsonArray? arr)
    {
        var list = new List<ResultSpec>();
        if (arr == null) return list;
        foreach (var node in arr)
        {
            var result = ParseResultNode(node);
            if (!IsAir(result.Item)) list.Add(result);
        }
        return list;
    }

    public static ResultSpec ParseResultNode(JsonNode? n)
    {
        var result = new ResultSpec();
        if (n is JsonObject obj)
        {
            result.Item = GetStr(obj, "item") ?? GetStr(obj, "id") ?? "minecraft:stone";
            result.Count = Math.Max(1, GetInt(obj, "count", 1));
            result.Nbt = GetStr(obj, "nbt");
            result.Chance = Math.Clamp(GetDouble(obj, "chance", 1.0), 0.0, 1.0);
        }
        else if (n is JsonValue v && v.TryGetValue<string>(out var id))
        {
            result.Item = id;
        }
        return result;
    }

    public static List<string> ParseConditions(JsonArray? arr)
    {
        var list = new List<string>();
        if (arr == null) return list;
        foreach (var node in arr)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var s)) list.Add(s);
            else if (node != null) list.Add(node.ToJsonString());
        }
        return list;
    }

    public static IngredientSpec ParseIng(JsonNode? n)
    {
        if (n == null) return new IngredientSpec();
        if (n is JsonArray arr)  // 数组配料取第一个
            return ParseIng(arr.FirstOrDefault());
        if (n is JsonObject obj)
        {
            // 原版数据包配料对象：{ "item": "minecraft:stick" } 或 { "tag": "minecraft:planks" }。
            // 旧实现直接 GetValue<string>() 会抛 InvalidOperationException，导致整份配方解析失败。
            var item = GetStr(obj, "item");
            if (!string.IsNullOrEmpty(item)) return new IngredientSpec { Item = item };
            var tag = GetStr(obj, "tag");
            if (!string.IsNullOrEmpty(tag))
                return new IngredientSpec { Tag = tag.StartsWith('#') ? tag : "#" + tag };
            return new IngredientSpec();
        }
        try { return IngredientSpec.Parse(n.GetValue<string>()); }
        catch { return new IngredientSpec(); }
    }

    // ---- 容错取值：字段类型异常（字符串数字 / 浮点整数）时不再导致整体解析失败 ----
    public static string? GetStr(JsonObject o, string name)
    {
        if (o[name] is not JsonValue v) return null;
        if (v.TryGetValue<string>(out var s)) return s;
        if (v.TryGetValue<double>(out var d)) return d.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    public static int GetInt(JsonObject o, string name, int def)
    {
        if (o[name] is not JsonValue v) return def;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (int)Math.Round(d);
        if (v.TryGetValue<string>(out var s) && int.TryParse(s, out var p)) return p;
        return def;
    }

    public static double GetDouble(JsonObject o, string name, double def)
    {
        if (o[name] is not JsonValue v) return def;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var p)) return p;
        return def;
    }

    public static JsonArray Array(IEnumerable<JsonNode?> nodes)
    {
        var arr = new JsonArray();
        foreach (var n in nodes) if (n != null) arr.Add(n);
        return arr;
    }
}

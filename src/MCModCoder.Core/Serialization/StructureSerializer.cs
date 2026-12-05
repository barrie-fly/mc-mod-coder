using System.Text.Json;
using System.Text.Json.Serialization;
using MCModCoder.Core.IO;
using MCModCoder.Core.Models;

namespace MCModCoder.Core.Serialization;

/// <summary>结构序列化 / 反序列化（工作台 .mcstructure.json 格式）</summary>
public static class StructureSerializer
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public static void Save(StructureData s, string file)
    {
        var json = JsonSerializer.Serialize(s, Opts);
        // 统一走 SafeFile：临时文件带唯一后缀 + 失败自动清理，
        // 与其它模块（项目文件/下载历史/配方库）保持同一套原子写盘语义。
        SafeFile.WriteAllText(file, json);
    }

    public static StructureData? Load(string file)
    {
        try
        {
            var s = JsonSerializer.Deserialize<StructureData>(File.ReadAllText(file), Opts);
            if (s == null) return null;
            // 手工编辑 / 旧存档可能把集合写成 null，或尺寸与坐标不匹配，统一归一化避免使用方崩溃
            s.Palette ??= new List<string> { "minecraft:air", "minecraft:stone" };
            s.Blocks ??= new Dictionary<string, int>();
            s.SizeX = Math.Clamp(s.SizeX, 1, 512);
            s.SizeY = Math.Clamp(s.SizeY, 1, 512);
            s.SizeZ = Math.Clamp(s.SizeZ, 1, 512);
            return s;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>导出为 Minecraft 原版结构方块兼容的文本描述（调色板 + 索引），便于核对</summary>
    public static string ExportPaletteCsv(StructureData s)
    {
        var lines = new List<string> { "index,block" };
        for (int i = 0; i < s.Palette.Count; i++)
            lines.Add($"{i},{s.Palette[i]}");
        return string.Join('\n', lines);
    }

    /// <summary>生成结构放置指令（/place template），名称净化为合法资源路径</summary>
    public static string GeneratePlaceCommand(StructureData s, string nameSpace = "mymod")
    {
        var path = SanitizePath(s.Name);
        return $"/place template {nameSpace}:{path} ~ ~ ~";
    }

    private static string SanitizePath(string s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in (string.IsNullOrWhiteSpace(s) ? "structure" : s).ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(c) || c is '/' or '.' or '-' or '_' ? c : '_');
        var r = sb.ToString().Trim('_');
        return r.Length == 0 ? "structure" : r;
    }
}

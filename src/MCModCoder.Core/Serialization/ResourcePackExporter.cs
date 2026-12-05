using System.IO.Compression;
using System.Text.Json.Nodes;
using MCModCoder.Core.Models;

namespace MCModCoder.Core.Serialization;

/// <summary>资源包结构自动生成 / 导出</summary>
public static class ResourcePackExporter
{
    /// <summary>
    /// 生成资源包目录结构。
    /// </summary>
    /// <param name="outputRoot">输出根目录</param>
    /// <param name="nameSpace">命名空间（模组 ID）</param>
    /// <param name="packFormat">资源包格式</param>
    /// <param name="textures">纹理列表（相对路径如 item/ruby，PNG 字节）</param>
    /// <param name="blockModels">方块模型（路径→模型 JSON）</param>
    public static List<string> Generate(string outputRoot, string nameSpace, int packFormat,
        IEnumerable<(string RelPath, byte[] Png)> textures,
        IEnumerable<(string RelPath, string Json)>? blockModels = null)
    {
        var written = new List<string>();
        Directory.CreateDirectory(outputRoot);
        // 命名空间作为目录名：净化非法字符，避免 "../../" 之类的值写出输出目录
        nameSpace = SanitizeNamespace(nameSpace);

        // pack.mcmeta
        var meta = Path.Combine(outputRoot, "pack.mcmeta");
        File.WriteAllText(meta, $$"""{ "pack": { "pack_format": {{packFormat}}, "description": "由MC模组代码工作台生成的资源包" } }""");
        written.Add(meta);
        var icon = Path.Combine(outputRoot, "pack.png");
        File.WriteAllBytes(icon, WriteablePngPlaceholder());
        written.Add(icon);

        string assets = Path.Combine(outputRoot, "assets", nameSpace);
        var assetsFull = Path.GetFullPath(assets);
        foreach (var (relRaw, png) in textures)
        {
            // 边界防御：空路径 / ".." / 盘符 / 非法字符一律跳过，防止写出输出目录
            var rel = SafeRelPath(relRaw);
            if (rel == null) continue;
            var pngPath = Path.GetFullPath(Path.Combine(assets, "textures", rel.Replace('/', Path.DirectorySeparatorChar) + ".png"));
            if (!pngPath.StartsWith(assetsFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
            File.WriteAllBytes(pngPath, png);
            written.Add(pngPath);

            // item 图标总是补一个 item/generated 模型；方块纹理在调用方未显式提供模型时才自动补 cube_all。
            // 原写法 `a || b && c` 的优先级把 blockModels==null 只绑到 block/ 分支，与注释语义不一致。
            bool autoModel = rel.StartsWith("item/") || (blockModels == null && rel.StartsWith("block/"));
            if (autoModel && rel.LastIndexOf('/') > 0)
            {
                var name = Path.GetFileNameWithoutExtension(rel);
                var modelPath = Path.GetFullPath(Path.Combine(assets, "models", rel.Replace('/', Path.DirectorySeparatorChar) + ".json"));
                if (!modelPath.StartsWith(assetsFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(modelPath)!);
                if (!File.Exists(modelPath))
                {
                    var parent = rel.StartsWith("item/") ? "item/generated" : "block/cube_all";
                    // 模型纹理引用格式为 "命名空间:相对 textures 的路径"，不能带 textures/ 前缀
                    var layer0 = $"{nameSpace}:{rel}";
                    var json = parent == "block/cube_all"
                        ? $$"""{ "parent": "block/cube_all", "textures": { "all": "{{layer0}}" } }"""
                        : $$"""{ "parent": "item/generated", "textures": { "layer0": "{{layer0}}" } }""";
                    File.WriteAllText(modelPath, json);
                    written.Add(modelPath);
                }
            }
        }

        if (blockModels != null)
            foreach (var (relRaw, json) in blockModels)
            {
                var rel = SafeRelPath(relRaw);
                if (rel == null) continue;
                var file = Path.GetFullPath(Path.Combine(assets, "models", rel.Replace('/', Path.DirectorySeparatorChar) + ".json"));
                if (!file.StartsWith(assetsFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, json);
                written.Add(file);
            }

        return written;
    }

    /// <summary>净化命名空间：仅保留字母数字与 _ - .，且不能以点开头/结尾</summary>
    private static string SanitizeNamespace(string? s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in s ?? "")
            sb.Append(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_');
        var r = sb.ToString().Trim('.', '_');
        return r.Length == 0 ? "mymod" : r;
    }

    /// <summary>净化相对路径：拒绝空段、"."、".."、盘符与文件名非法字符；返回以 / 分隔的安全路径</summary>
    private static string? SafeRelPath(string? raw)
    {
        var rel = (raw ?? "").Replace('\\', '/').Trim('/');
        if (rel.Length == 0) return null;
        var invalid = Path.GetInvalidFileNameChars();
        var segments = rel.Split('/');
        if (segments.Any(s => s.Length == 0 || s is "." or ".." || s.Contains(':') || s.IndexOfAny(invalid) >= 0))
            return null;
        return string.Join('/', segments);
    }

    /// <summary>将资源包目录打包为 .zip（可直接放入 resourcepacks）</summary>
    public static string PackAsZip(string outputRoot, string zipPath)
    {
        if (!Directory.Exists(outputRoot))
            throw new DirectoryNotFoundException($"资源包目录不存在：{outputRoot}");
        var zipFull = Path.GetFullPath(zipPath);
        // 防止把输出目录自身打包进自身（zip 会落在 outputRoot 内时出问题）
        if (zipFull.StartsWith(Path.GetFullPath(outputRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("zip 输出路径不能位于资源包目录内部。");
        if (File.Exists(zipFull)) File.Delete(zipFull);
        ZipFile.CreateFromDirectory(outputRoot, zipFull);
        return zipPath;
    }

    private static byte[] WriteablePngPlaceholder()
    {
        // 1×1 半透明灰 PNG（内置 base64）
        return Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGBgAAAABQABh6FO1AAAAABJRU5ErkJggg==");
    }
}

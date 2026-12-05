using System.IO;
using MCModCoder.Core.Models;

namespace MCModCoder.Core.Services;

/// <summary>全局快速搜索结果条目（模块 / 工作区资产 / 代码行）</summary>
public class WorkspaceSearchHit
{
    /// <summary>可导航的模块 key（空表示无跳转目标）</summary>
    public string Module { get; set; } = "";
    /// <summary>分类徽标：模块 / 纹理 / 配方 / 结构 / 地图 / 地牢 / 光影 / 特效 / 模组 / 整合包 / 代码</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>路径或匹配行摘要</summary>
    public string Detail { get; set; } = "";
    /// <summary>关联文件（代码类结果支持在代码编辑器中打开并跳转到行）</summary>
    public string? FilePath { get; set; }
    public int Line { get; set; }
    public int Score { get; set; }
}

/// <summary>
/// 全局快速搜索引擎：关键词即时检索全部功能模块、项目工作区资产与源码，
/// 按匹配度评分排序，支持定位到具体模块或代码行。
/// 扫描会跳过 bin/obj/.git 等产物目录，并限制文件数与命中数，避免大项目卡住输入。
/// </summary>
public static class WorkspaceSearch
{
    /// <summary>单次搜索最多扫描的源码文件数（超出后按目录顺序截断，保证响应时间有上界）。</summary>
    private const int MaxCodeFiles = 4000;
    /// <summary>单次搜索最多扫描的工作区资产文件数。</summary>
    private const int MaxAssetFiles = 6000;
    /// <summary>单次搜索最多累计的命中条数（最终还会按 max 截断）。</summary>
    private const int MaxHits = 400;

    /// <summary>这些目录是构建产物 / 依赖缓存，搜索时直接剪枝。</summary>
    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".gradle", "build", "node_modules", ".idea", ".vs", "out"
    };

    private static readonly (string Key, string Name, string[] Aliases)[] Modules =
    {
        ("overview",  "项目总览",       new[] { "首页", "总览", "最近项目", "home" }),
        ("pixel",     "物品图像设计",   new[] { "像素", "画布", "纹理", "贴图", "图层", "texture", "paint", "item" }),
        ("ai",        "AI 图像生成",    new[] { "ai", "生成", "绘图", "文生图", "dall-e", "sd", "图像", "image" }),
        ("recipe",    "配方设置",       new[] { "合成", "熔炉", "高炉", "烟熏", "锻造", "配方", "recipe", "crafting" }),
        ("structure", "多方块结构设计", new[] { "结构", "体素", "放置指令", "structure", "3d" }),
        ("map",       "地图编辑",       new[] { "地形", "群系", "矿物", "高度图", "map", "terrain", "worldgen" }),
        ("dungeon",   "地牢编辑",       new[] { "地牢", "房间", "走廊", "宝物房", "dungeon" }),
        ("code",      "代码编写",       new[] { "代码", "编辑器", "补全", "片段", "java", "glsl", "json", "git" }),
        ("devenv",    "开发环境",       new[] { "新建项目", "构建", "打包", "部署", "设置", "依赖", "gradle", "向导" }),
        ("import",    "资源导入",       new[] { "下载", "搜索模组", "整合包", "模组", "modrinth", "curseforge", "remote", "mod" }),
        ("test",      "测试工具",       new[] { "测试", "日志", "分析", "性能", "监控", "热重载", "test", "log" }),
        ("sim",       "模拟运行",       new[] { "模拟", "红石", "电路", "实体", "信号", "simulate", "redstone" }),
        ("shader",    "光影编辑",       new[] { "光影", "阴影", "雾", "太阳", "光照", "shader" }),
        ("render",    "渲染编辑",       new[] { "渲染", "粒子", "材质", "动画", "特效", "render", "effect", "particle" }),
    };

    /// <summary>工作区子目录约定（与 AppContext 的目录约定保持一致）</summary>
    public static string WsDir(string projectDir, string sub) => Path.Combine(projectDir, "workspace", sub);

    /// <summary>执行全局搜索（关键词即时检索，返回按匹配度排序的 ≤ max 条结果）</summary>
    public static List<WorkspaceSearchHit> Search(McProject? project, string keyword, int max = 30,
        CancellationToken ct = default)
    {
        var kw = (keyword ?? "").Trim();
        var hits = new List<WorkspaceSearchHit>();
        if (kw.Length == 0) return hits;
        ct.ThrowIfCancellationRequested();

        SearchModules(kw, hits);
        if (project != null && !string.IsNullOrEmpty(project.ProjectDir))
        {
            SearchAssets(project.ProjectDir, kw, hits, ct);
            SearchCode(Path.Combine(project.ProjectDir, "src"), kw, hits, ct);
        }

        ct.ThrowIfCancellationRequested();
        return hits.OrderByDescending(h => h.Score).ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
                   .Take(max).ToList();
    }

    /// <summary>
    /// 在后台线程执行搜索。UI 侧配合 CancellationToken 使用：输入变化时取消上一次搜索，
    /// 避免大项目扫描阻塞界面或旧结果覆盖新结果。
    /// </summary>
    public static Task<List<WorkspaceSearchHit>> SearchAsync(McProject? project, string keyword,
        int max = 30, CancellationToken ct = default)
        => Task.Run(() => Search(project, keyword, max, ct), ct);

    // ---------- 模块索引 ----------
    private static void SearchModules(string kw, List<WorkspaceSearchHit> hits)
    {
        foreach (var (key, name, aliases) in Modules)
        {
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                hits.Add(new WorkspaceSearchHit
                {
                    Module = key, Kind = "模块", Title = name,
                    Detail = "打开功能模块", Score = name.StartsWith(kw, StringComparison.OrdinalIgnoreCase) ? 120 : 100
                });
                continue;
            }
            var alias = aliases.FirstOrDefault(a => a.Contains(kw, StringComparison.OrdinalIgnoreCase));
            if (alias != null)
                hits.Add(new WorkspaceSearchHit
                {
                    Module = key, Kind = "模块", Title = name,
                    Detail = $"匹配关键词「{alias}」", Score = 85
                });
        }
    }

    // ---------- 工作区资产 ----------
    private static void SearchAssets(string projectDir, string kw, List<WorkspaceSearchHit> hits,
        CancellationToken ct)
    {
        // (子目录, 分类徽标, 模块, 是否扫描文件内容, 扩展名过滤)
        var catalog = new (string Sub, string Kind, string Module, bool ScanContent, string Ext)[]
        {
            ("textures",   "纹理",   "pixel",     false, ".png"),
            ("recipes",    "配方",   "recipe",    true,  ".json"),
            ("structures", "结构",   "structure", true,  ".json"),
            ("maps",       "地图",   "map",       true,  ".json"),
            ("dungeons",   "地牢",   "dungeon",   true,  ".json"),
            ("shaders",    "光影",   "shader",    true,  ".json"),
            ("effects",    "特效",   "render",    true,  ".json"),
        };

        var scannedFiles = 0;
        foreach (var (sub, kind, module, scanContent, ext) in catalog)
        {
            if (hits.Count >= MaxHits) return;
            ct.ThrowIfCancellationRequested();

            var dir = WsDir(projectDir, sub);
            if (!Directory.Exists(dir)) continue;
            string[] files;
            try { files = Directory.GetFiles(dir, "*" + ext); } catch { continue; }

            foreach (var file in files)
            {
                if (hits.Count >= MaxHits || scannedFiles++ >= MaxAssetFiles) return;
                ct.ThrowIfCancellationRequested();

                string name = Path.GetFileNameWithoutExtension(file);
                if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    hits.Add(new WorkspaceSearchHit
                    {
                        Module = module, Kind = kind, Title = name, FilePath = file,
                        Detail = file, Score = name.StartsWith(kw, StringComparison.OrdinalIgnoreCase) ? 95 : 75
                    });
                }
                if (scanContent)
                    ScanTextFile(file, kw, kind, module, hits, perFileLimit: 2, ct);
            }
        }

        // 已下载的远程资源文件名
        var remote = WsDir(projectDir, Path.Combine("remote", "mods"));
        if (Directory.Exists(remote))
        {
            try
            {
                foreach (var file in Directory.GetFiles(remote))
                {
                    if (hits.Count >= MaxHits) return;
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                        hits.Add(new WorkspaceSearchHit
                        {
                            Module = "import", Kind = "模组", Title = name, FilePath = file,
                            Detail = file, Score = 70
                        });
                }
            }
            catch { }
        }
    }

    // ---------- 源码行级检索 ----------
    private static void SearchCode(string codeDir, string kw, List<WorkspaceSearchHit> hits,
        CancellationToken ct)
    {
        if (!Directory.Exists(codeDir)) return;

        foreach (var file in EnumerateSourceFiles(codeDir, ct))
        {
            if (hits.Count >= MaxHits) return;
            ct.ThrowIfCancellationRequested();
            ScanTextFile(file, kw, "代码", "code", hits, perFileLimit: 3, ct);
        }
    }

    /// <summary>
    /// 迭代遍历源码目录：剪掉 bin/obj/.git 等产物目录，限制总文件数，
    /// 避免在含大量构建产物的项目里扫描数万文件。
    /// </summary>
    private static IEnumerable<string> EnumerateSourceFiles(string root, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        var scanned = 0;

        while (stack.Count > 0 && scanned < MaxCodeFiles)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();

            string[] subDirs;
            try { subDirs = Directory.GetDirectories(dir); } catch { continue; }
            foreach (var sub in subDirs)
            {
                var name = Path.GetFileName(sub);
                if (!SkippedDirs.Contains(name)) stack.Push(sub);
            }

            string[] files;
            try { files = Directory.GetFiles(dir); } catch { continue; }
            foreach (var file in files)
            {
                if (!IsSourceFile(file)) continue;
                yield return file;
                if (++scanned >= MaxCodeFiles) yield break;
            }
        }
    }

    private static bool IsSourceFile(string file) =>
        file.EndsWith(".java", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".glsl", StringComparison.OrdinalIgnoreCase);

    /// <summary>扫描单个文本文件的内容匹配行（限制每个文件的命中数与文件大小）</summary>
    private static void ScanTextFile(string file, string kw, string kind, string module,
        List<WorkspaceSearchHit> hits, int perFileLimit, CancellationToken ct)
    {
        try
        {
            var fi = new FileInfo(file);
            if (fi.Length > 512 * 1024) return; // 跳过超大文件

            string name = Path.GetFileNameWithoutExtension(file);
            int found = 0;
            int lineNo = 0;
            // 流式逐行读取：命中数够了立即停，不必把整个文件读进内存
            foreach (var line in File.ReadLines(file))
            {
                if (found >= perFileLimit || hits.Count >= MaxHits) break;
                ct.ThrowIfCancellationRequested();
                lineNo++;
                if (!line.Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;

                var snippet = line.Trim();
                if (snippet.Length > 110) snippet = snippet[..110] + "…";
                hits.Add(new WorkspaceSearchHit
                {
                    Module = module, Kind = kind, Title = name, FilePath = file, Line = lineNo,
                    Detail = $"{Relative(file)}:{lineNo}  {snippet}",
                    Score = 55 - found * 2
                });
                found++;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* 文件占用或读取失败，忽略 */ }
    }

    /// <summary>定位路径的"根锚点"（workspace / src），用于把绝对路径裁成便于阅读的相对路径</summary>
    private static readonly string[] PathAnchors = { "workspace", "src" };

    private static string Relative(string fullPath)
    {
        try
        {
            // 按"路径段"匹配而不是裸子串：旧实现用 IndexOf("src")，
            // 会把 D:\mysrc\... / D:\myworkspace2\... 里的片段当成根目录，
            // 也可能命中文件名中的 src，导致显示的相对路径错位。
            var parts = fullPath.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            foreach (var anchor in PathAnchors)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    if (!string.Equals(parts[i], anchor, StringComparison.OrdinalIgnoreCase)) continue;
                    if (i == parts.Length - 1) break;   // 锚点正好是末段（无后续路径）→ 退回文件名
                    return string.Join('/', parts[i..]);
                }
            }
        }
        catch { }
        return Path.GetFileName(fullPath);
    }
}

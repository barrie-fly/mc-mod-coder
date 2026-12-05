using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using MCModCoder.Core.Ai;
using MCModCoder.Core.IO;
using MCModCoder.Core.Models;

namespace MCModCoder.Core.Services;

/// <summary>构建方式</summary>
public enum BuildMode
{
    /// <summary>真实 Gradle 构建（需要项目自带 gradlew.bat）</summary>
    Real,
    /// <summary>内置构建：不调用 Gradle，直接把资源与加载器元数据打包成 jar（不含已编译字节码）</summary>
    Simulated,
}

/// <summary>一次构建的结果</summary>
public sealed class BuildOutcome
{
    public bool Success { get; init; }
    public BuildMode Mode { get; init; }
    /// <summary>产出的 jar 绝对路径（失败时为 null）</summary>
    public string? JarPath { get; init; }
    /// <summary>输出目录绝对路径</summary>
    public string OutputDir { get; init; } = "";
    public int JavaFiles { get; init; }
    public int ResourceFiles { get; init; }
    public int ExitCode { get; init; }
    /// <summary>面向用户的一句话结论（含能力边界说明）</summary>
    public string Message { get; init; } = "";
    /// <summary>失败时的日志尾部，便于定位</summary>
    public IReadOnlyList<string> LogTail { get; init; } = Array.Empty<string>();

    /// <summary>jar 相对项目根目录的路径（用于展示/写配置）</summary>
    public string RelativeJarPath(McProject p)
    {
        if (JarPath == null || string.IsNullOrWhiteSpace(p.ProjectDir)) return "";
        try { return Path.GetRelativePath(p.ProjectDir, JarPath).Replace('\\', '/'); }
        catch { return JarPath; }
    }
}

/// <summary>
/// 项目构建服务：真实 Gradle 构建与内置构建的统一实现。
/// 工作台 UI 与 AI 技能共用此处逻辑，避免两处各写一套（此前 UI 侧只打日志、不产出任何文件）。
/// </summary>
public static class ProjectBuilder
{
    /// <summary>内置构建的 jar 版本号（与脚手架/元数据中写入的 version 保持一致）</summary>
    public const string ArtifactVersion = "1.0.0";

    /// <summary>项目是否已具备 Gradle Wrapper（可执行真实构建）</summary>
    public static bool HasWrapper(McProject p)
    {
        if (string.IsNullOrWhiteSpace(p.ProjectDir)) return false;
        return File.Exists(Path.Combine(p.ProjectDir, "gradlew.bat"));
    }

    /// <summary>解析构建输出目录（相对路径 → 绝对路径；空值回落到 build/libs）</summary>
    public static string ResolveOutputDir(McProject p)
    {
        var rel = string.IsNullOrWhiteSpace(p.Build.OutputDir) ? "build/libs" : p.Build.OutputDir.Trim();
        rel = rel.Replace('/', Path.DirectorySeparatorChar);
        // 防止用户填了绝对路径或 .. 把产物写到项目外
        if (Path.IsPathRooted(rel) || rel.Split(Path.DirectorySeparatorChar).Contains("..")) rel = "build/libs";
        return Path.GetFullPath(Path.Combine(p.ProjectDir, rel));
    }

    /// <summary>按项目状态自动选择构建方式（有 gradlew.bat → 真实构建，否则内置构建）</summary>
    public static Task<BuildOutcome> BuildAsync(McProject p, Action<string>? log, CancellationToken ct = default)
        => HasWrapper(p) ? BuildRealAsync(p, log, ct) : Task.FromResult(BuildSimulated(p, log, ct));

    // ================= 真实 Gradle 构建 =================

    /// <summary>调用项目自带 gradlew.bat 执行真实构建，返回最新产出的 jar</summary>
    public static async Task<BuildOutcome> BuildRealAsync(McProject p, Action<string>? log, CancellationToken ct = default)
    {
        var outDir = ResolveOutputDir(p);
        var gradlew = Path.Combine(p.ProjectDir, "gradlew.bat");
        if (!File.Exists(gradlew))
            return new BuildOutcome { Success = false, Mode = BuildMode.Real, OutputDir = outDir, Message = "未找到 gradlew.bat，无法执行真实构建。" };

        log?.Invoke("> 检测到 gradlew.bat，执行真实 Gradle 构建…");
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{gradlew}\" build --console=plain {(p.Build.ParallelBuild ? "--parallel" : "")} {p.Build.ExtraGradleArgs}".Trim(),
            WorkingDirectory = p.ProjectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var proc = new Process { StartInfo = psi };
        var tail = new List<string>();
        var gate = new object();
        void Push(string line)
        {
            lock (gate) { tail.Add(line); if (tail.Count > 200) tail.RemoveAt(0); }
            log?.Invoke("  | " + line);
        }

        proc.OutputDataReceived += (_, e) => { if (e.Data != null) Push(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Push("[stderr] " + e.Data); };

        try
        {
            proc.Start();
        }
        catch (Exception ex)
        {
            return new BuildOutcome { Success = false, Mode = BuildMode.Real, OutputDir = outDir, Message = "无法启动 Gradle 进程：" + ex.Message };
        }

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            // 异步输出可能在 Exit 之后才排空，再等一轮确保日志完整
            proc.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            var why = ct.IsCancellationRequested ? "构建已被用户停止。" : "Gradle 构建超时（10 分钟），已终止进程。";
            return new BuildOutcome
            {
                Success = false, Mode = BuildMode.Real, OutputDir = outDir,
                Message = why, LogTail = Snapshot(tail, gate),
            };
        }

        var jar = LatestJar(outDir);
        var snapshot = Snapshot(tail, gate);
        if (proc.ExitCode != 0 || jar == null)
            return new BuildOutcome
            {
                Success = false, Mode = BuildMode.Real, OutputDir = outDir, ExitCode = proc.ExitCode,
                Message = jar == null && proc.ExitCode == 0
                    ? $"Gradle 退出码为 0，但在 {outDir} 下没有找到 jar 产物。"
                    : $"Gradle 构建失败（退出码 {proc.ExitCode}），请检查日志。",
                LogTail = snapshot,
            };

        return new BuildOutcome
        {
            Success = true, Mode = BuildMode.Real, OutputDir = outDir, JarPath = jar, ExitCode = 0,
            Message = $"Gradle 构建成功：{Path.GetFileName(jar)}",
            LogTail = snapshot,
        };
    }

    // ================= 内置构建 =================

    /// <summary>
    /// 内置构建：不依赖 JDK/Gradle，把资源目录与加载器元数据打包为可分发 jar。
    /// 注意：该 jar 不包含已编译的 class 字节码，装入游戏无法运行——它用于校验资源结构、
    /// 配方数据与打包元数据是否正确，以及在没有构建环境的机器上产出可视化的分发骨架。
    /// </summary>
    public static BuildOutcome BuildSimulated(McProject p, Action<string>? log, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(p.ProjectDir) || !Directory.Exists(p.ProjectDir))
            return new BuildOutcome { Success = false, Mode = BuildMode.Simulated, Message = "项目目录不存在，无法构建。" };

        var srcDir = Path.Combine(p.ProjectDir, "src");
        var resDir = Path.Combine(srcDir, "main", "resources");
        int javaFiles = 0, resFiles = 0;
        try { if (Directory.Exists(srcDir)) javaFiles = Directory.EnumerateFiles(srcDir, "*.java", SearchOption.AllDirectories).Count(); } catch { }
        try { if (Directory.Exists(resDir)) resFiles = Directory.EnumerateFiles(resDir, "*", SearchOption.AllDirectories).Count(); } catch { }
        ct.ThrowIfCancellationRequested();

        log?.Invoke($"> Java {p.Build.JavaVersion} · Loader {p.ModLoader} · MC {p.McVersion}");
        log?.Invoke($"> 扫描源码 {javaFiles} 个 .java、资源 {resFiles} 个文件");

        var libsDir = ResolveOutputDir(p);
        Directory.CreateDirectory(libsDir);
        var modid = CleanId(p.ModId);
        var jarPath = Path.Combine(libsDir, $"{modid}-{ArtifactVersion}.jar");

        try
        {
            // 先写临时文件再原子替换：构建中途失败不会留下半截 jar
            var tmp = jarPath + ".tmp";
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }

            ct.ThrowIfCancellationRequested();
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                void AddText(string name, string content)
                {
                    if (!entries.Add(name)) return;
                    var e = zip.CreateEntry(name, CompressionLevel.Optimal);
                    using var w = new StreamWriter(e.Open(), new UTF8Encoding(false)) { NewLine = "\n" };
                    w.Write(content);
                }

                AddText("META-INF/MANIFEST.MF",
                    "Manifest-Version: 1.0\r\n" +
                    $"Implementation-Title: {SingleLine(p.Name)}\r\n" +
                    $"Implementation-Version: {ArtifactVersion}\r\n" +
                    $"Implementation-Vendor: {SingleLine(p.Author)}\r\n\r\n");

                switch (p.ModLoader)
                {
                    case "NeoForge":
                        AddText("META-INF/neoforge.mods.toml", LoaderToml(p, modid, "neoforge"));
                        break;
                    case "Fabric" or "Rift":
                        AddText("fabric.mod.json",
                            $$"""{ "schemaVersion": 1, "id": "{{modid}}", "version": "{{ArtifactVersion}}", "name": "{{JsonStr(p.Name)}}" }""");
                        break;
                    default:
                        AddText("META-INF/mods.toml", LoaderToml(p, modid, "forge"));
                        if (p.McVersion == "1.12.2")
                            AddText("mcmod.info",
                                $$"""[{ "modid": "{{modid}}", "name": "{{JsonStr(p.Name)}}", "version": "{{ArtifactVersion}}", "mcversion": "{{p.McVersion}}" }]""");
                        break;
                }

                AddText("pack.mcmeta",
                    $$"""{ "pack": { "pack_format": {{McVersions.Find(p.McVersion)?.PackFormat ?? 15}}, "description": "{{JsonStr(p.Name)}} 资源" } }""");

                if (Directory.Exists(resDir))
                {
                    foreach (var f in Directory.EnumerateFiles(resDir, "*", SearchOption.AllDirectories))
                    {
                        ct.ThrowIfCancellationRequested();
                        var entry = Path.GetRelativePath(resDir, f).Replace('\\', '/');
                        if (!entries.Add(entry)) continue;
                        var ze = zip.CreateEntry(entry, CompressionLevel.Optimal);
                        using var s = ze.Open();
                        using var src = File.OpenRead(f);
                        src.CopyTo(s);
                    }
                }
            }

            if (File.Exists(jarPath)) File.Delete(jarPath);
            File.Move(tmp, jarPath);

            log?.Invoke($"> 已写出 {Path.GetRelativePath(p.ProjectDir, jarPath).Replace('\\', '/')}");
            log?.Invoke("> 内置构建不含已编译 class：可在游戏外校验资源/配方/元数据，装入游戏需改用真实构建。");

            return new BuildOutcome
            {
                Success = true, Mode = BuildMode.Simulated, OutputDir = libsDir, JarPath = jarPath,
                JavaFiles = javaFiles, ResourceFiles = resFiles,
                Message = $"内置构建完成：{Path.GetFileName(jarPath)}（{javaFiles} 源码 / {resFiles} 资源；不含已编译字节码）",
            };
        }
        catch (OperationCanceledException)
        {
            TryDelete(jarPath + ".tmp");
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(jarPath + ".tmp");
            return new BuildOutcome
            {
                Success = false, Mode = BuildMode.Simulated, OutputDir = libsDir,
                JavaFiles = javaFiles, ResourceFiles = resFiles,
                Message = "内置构建失败：" + ex.Message,
            };
        }
    }

    // ================= Gradle Wrapper 引导 =================

    /// <summary>
    /// 为缺少 Wrapper 的项目补齐 gradlew 启动脚本与 gradle-wrapper.properties。
    /// gradle-wrapper.jar 是二进制分发物，无法凭空生成：这里只写脚本与配置，
    /// 并返回是否仍需要用户执行一次 `gradle wrapper`（有本机 Gradle 时会自动尝试）。
    /// </summary>
    public static WrapperBootstrapResult EnsureWrapper(McProject p, Action<string>? log = null)
    {
        var result = new WrapperBootstrapResult();
        if (string.IsNullOrWhiteSpace(p.ProjectDir) || !Directory.Exists(p.ProjectDir))
        {
            result.Message = "项目目录不存在。";
            return result;
        }

        var gradleVer = ResolveGradleVersion(p.McVersion, p.ModLoader);
        var wrapDir = Path.Combine(p.ProjectDir, "gradle", "wrapper");
        Directory.CreateDirectory(wrapDir);

        var propsPath = Path.Combine(wrapDir, "gradle-wrapper.properties");
        SafeFile.WriteAllText(propsPath,
            "distributionBase=GRADLE_USER_HOME\n" +
            "distributionPath=wrapper/dists\n" +
            $"distributionUrl=https\\://services.gradle.org/distributions/gradle-{gradleVer}-bin.zip\n" +
            "networkTimeout=10000\n" +
            "validateDistributionUrl=true\n" +
            "zipStoreBase=GRADLE_USER_HOME\n" +
            "zipStorePath=wrapper/dists\n", backup: false);
        result.WroteProperties = true;

        // gradlew.bat：标准 Gradle Wrapper 启动脚本（依赖 gradle-wrapper.jar）
        var batPath = Path.Combine(p.ProjectDir, "gradlew.bat");
        if (!File.Exists(batPath))
        {
            SafeFile.WriteAllText(batPath, GradlewBat, backup: false);
            result.WroteScript = true;
        }

        var jarPath = Path.Combine(wrapDir, "gradle-wrapper.jar");
        result.HasWrapperJar = File.Exists(jarPath);

        if (!result.HasWrapperJar)
        {
            // 本机若有 gradle，可直接产出 wrapper（含 jar）
            if (TryRunGradleWrapper(p, log))
            {
                result.HasWrapperJar = File.Exists(jarPath);
                result.GeneratedByLocalGradle = result.HasWrapperJar;
            }
        }

        result.Message = result.HasWrapperJar
            ? $"已补齐 Gradle Wrapper（gradle {gradleVer}），现在可以执行真实构建。"
            : $"已写入 gradle-wrapper.properties（gradle {gradleVer}）与 gradlew.bat。缺少 gradle-wrapper.jar：请在本机执行一次 `gradle wrapper --gradle-version {gradleVer}`，或从任一 Gradle 项目复制该 jar 到 gradle/wrapper/。";
        log?.Invoke(result.Message);
        return result;
    }

    /// <summary>按 MC 版本与加载器选择匹配的 Gradle 主版本（模组开发强制要求，选错会构建失败）</summary>
    public static string ResolveGradleVersion(string mcVersion, string loader)
    {
        var ver = McVersions.Find(mcVersion);
        var java = ver?.JavaVersion ?? "";
        if (java == "8") return "7.6.4";                     // 1.12.2 及更早：Gradle 8 不支持 Java 8 编译链
        if (loader == "Fabric" && mcVersion is "1.20.1" or "1.19.2") return "8.1.1";
        return "8.8";
    }

    private static bool TryRunGradleWrapper(McProject p, Action<string>? log)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "gradle",
                Arguments = "wrapper",
                WorkingDirectory = p.ProjectDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) log?.Invoke("  | " + e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) log?.Invoke("  | [stderr] " + e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            if (!proc.WaitForExit(180_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            proc.WaitForExit();
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;   // 本机没有 gradle：属正常情况，由调用方给出人工指引
        }
    }

    // ================= 内部工具 =================

    private static string? LatestJar(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            return Directory.GetFiles(dir, "*.jar")
                .Where(f => !f.EndsWith(".sources.jar", StringComparison.OrdinalIgnoreCase)
                         && !f.EndsWith(".javadoc.jar", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private static List<string> Snapshot(List<string> tail, object gate)
    {
        lock (gate) return tail.TakeLast(20).ToList();
    }

    internal static string CleanId(string? raw)
    {
        var id = GenerateCodeSkill.SanitizeId(raw ?? "").ToLowerInvariant();
        return id.Length == 0 ? "mymod" : id;
    }

    private static string SingleLine(string? s) => (s ?? "").Replace("\r", " ").Replace("\n", " ");

    private static string JsonStr(string? s) =>
        (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");

    private static string TomlStr(string? s) => JsonStr(s);

    private static string LoaderToml(McProject p, string modid, string loader)
    {
        var loaderRange = loader switch
        {
            "neoforge" => "[1,)",
            _ when p.McVersion == "1.12.2" => "[14,)",
            _ => "[36,)",
        };
        return
        $$"""
        modLoader = "javafml"
        loaderVersion = "{{loaderRange}}"
        license = "All Rights Reserved"

        [[mods]]
        modId = "{{modid}}"
        version = "{{ArtifactVersion}}"
        displayName = "{{TomlStr(p.Name)}}"
        authors = "{{TomlStr(p.Author)}}"
        description = "{{TomlStr(p.Description)}}"

        [[dependencies.{{modid}}]]
        modId = "{{loader}}"
        mandatory = true
        versionRange = "{{loaderRange}}"
        ordering = "NONE"
        """;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static string GradlewBat =>
        "@rem Gradle wrapper startup script for Windows\r\n" +
        "@rem 由 MCModCoder 生成；需要 gradle/wrapper/gradle-wrapper.jar 才能运行\r\n" +
        "@if \"%DEBUG%\" == \"\" @echo off\r\n" +
        "setlocal\r\n" +
        "set DIRNAME=%~dp0\r\n" +
        "if \"%DIRNAME%\" == \"\" set DIRNAME=.\r\n" +
        "set APP_BASE_NAME=%~n0\r\n" +
        "set APP_HOME=%DIRNAME%\r\n" +
        "set DEFAULT_JVM_OPTS=\"-Xmx64m\" \"-Xms64m\"\r\n" +
        "set CLASSPATH=%APP_HOME%gradle\\wrapper\\gradle-wrapper.jar\r\n" +
        "if exist \"%JAVA_HOME%\\bin\\java.exe\" set JAVA_EXE=%JAVA_HOME%\\bin\\java.exe\r\n" +
        "if not defined JAVA_EXE set JAVA_EXE=java.exe\r\n" +
        "\"%JAVA_EXE%\" %DEFAULT_JVM_OPTS% %JAVA_OPTS% -classpath \"%CLASSPATH%\" org.gradle.wrapper.GradleWrapperMain %*\r\n" +
        "endlocal\r\n";
}

/// <summary>Gradle Wrapper 引导结果</summary>
public sealed class WrapperBootstrapResult
{
    public bool WroteProperties { get; set; }
    public bool WroteScript { get; set; }
    /// <summary>gradle/wrapper/gradle-wrapper.jar 是否已存在</summary>
    public bool HasWrapperJar { get; set; }
    /// <summary>是否由本机 gradle 自动生成（含 jar）</summary>
    public bool GeneratedByLocalGradle { get; set; }
    public string Message { get; set; } = "";
}

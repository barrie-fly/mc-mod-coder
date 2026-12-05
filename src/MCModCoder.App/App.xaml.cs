using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace MCModCoder;

public partial class App : Application
{
    /// <summary>崩溃日志文件路径（%APPDATA%\MCModCoder\logs）</summary>
    public static string ErrorLogDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MCModCoder", "logs");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        // UI 冒烟模式：MCModCoder.exe --smoke-ui <结果文件路径>
        // 逐个实例化全部页面，把 BAML 加载结果（含完整异常链）写入结果文件后退出。
        // 用于在无法交互操作 GUI 的环境里自动定位"页面崩溃"。
        if (e.Args.Length > 0 && e.Args[0] == "--smoke-ui")
        {
            RunUiSmoke(e.Args.Length > 1 ? e.Args[1] : "ui-smoke-result.txt");
            Shutdown(0);
            return;
        }

        // 深链启动：MCModCoder.exe --project "D:\mods\RubyMod\RubyMod.mcmproj.json"
        // 也接受目录路径（自动查找其中的 *.mcmproj.json）。窗口由 StartupUri 创建，
        // 因此延迟到消息循环空闲时再打开项目，确保 MainWindow 已就绪。
        var projectArg = FindProjectArgument(e.Args);
        if (projectArg is not null)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MainWindow is MainWindow window) window.OpenProjectFromPath(projectArg);
            }), DispatcherPriority.ApplicationIdle);
        }

        // 全局异常兜底：未处理异常记录完整异常链并弹出根因提示，恢复运行而不是崩溃退出
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                args.Handled = true;
                var detail = Describe(args.Exception);
                WriteErrorLog(detail);
                var root = args.Exception.GetBaseException();
                MessageBox.Show(
                    "发生未预期的错误，程序已恢复运行。若反复出现，请重启应用或联系开发者。\n\n" +
                    "错误信息：" + (root.Message.Length > 0 ? root.Message : args.Exception.Message) + "\n\n" +
                    "详细日志：" + Path.Combine(ErrorLogDir,
                        "error-" + DateTime.Now.ToString("yyyyMMdd") + ".log"),
                    "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { /* 兜底处理本身不能再抛异常 */ }
        };

        // 后台任务未观察异常：记录并吞掉，避免进程终止
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            try { WriteErrorLog("未观察的后台任务异常：\n" + Describe(args.Exception)); }
            catch { }
            args.SetObserved();
        };

        // 非 UI 线程兜底：线程池/手动线程的未处理异常会直接终止进程（不走 Dispatcher 事件），
        // 这里尽力留一份完整日志，便于事后定位（进程通常已无法挽救）
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try
            {
                if (args.ExceptionObject is Exception ex)
                    WriteErrorLog("致命异常（非 UI 线程，进程即将退出，IsTerminating=" + args.IsTerminating + "）：\n" + Describe(ex));
                else
                    WriteErrorLog("致命异常（非 Exception 对象）：" + args.ExceptionObject);
            }
            catch { /* 兜底处理本身不能再抛异常 */ }
        };
    }

    /// <summary>解析 --project &lt;path&gt; / --project=&lt;path&gt; / -p &lt;path&gt; 启动参数。</summary>
    private static string? FindProjectArgument(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if ((a.Equals("--project", StringComparison.OrdinalIgnoreCase) ||
                 a.Equals("-p", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length)
                return args[i + 1];

            if (a.StartsWith("--project=", StringComparison.OrdinalIgnoreCase))
            {
                var value = a["--project=".Length..].Trim('"');
                if (value.Length > 0) return value;
            }
        }
        return null;
    }

    /// <summary>展开异常链（含内部异常与关键堆栈）为可读文本</summary>
    private static string Describe(Exception ex)
    {
        var sb = new StringBuilder();
        sb.AppendLine("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        var cur = (Exception?)ex;
        int level = 0;
        while (cur != null)
        {
            sb.AppendLine($"[{level}] {cur.GetType().FullName}: {cur.Message}");
            if (cur.StackTrace is { } st)
            {
                var lines = st.Split('\n').Take(10);
                foreach (var line in lines) sb.AppendLine("    " + line.Trim());
            }
            cur = cur.InnerException;
            level++;
        }
        return sb.ToString();
    }

    /// <summary>追加写入错误日志（按天分文件），失败时静默</summary>
    private static void WriteErrorLog(string content)
    {
        try
        {
            Directory.CreateDirectory(ErrorLogDir);
            File.AppendAllText(Path.Combine(ErrorLogDir, "error-" + DateTime.Now.ToString("yyyyMMdd") + ".log"),
                "========\n" + content + "\n", Encoding.UTF8);
        }
        catch { }
    }

    // ================= UI 冒烟测试（--smoke-ui） =================

    /// <summary>在真实主题资源下逐个实例化全部页面，输出每页加载结果与完整异常链</summary>
    private static void RunUiSmoke(string resultPath)
    {
        var sb = new StringBuilder();
        try
        {
            int failed = 0;
            var asm = typeof(App).Assembly;
            var viewTypes = asm.GetTypes()
                .Where(t => typeof(System.Windows.Controls.UserControl).IsAssignableFrom(t) && !t.IsAbstract)
                .OrderBy(t => t.Name);

            foreach (var t in viewTypes)
            {
                try
                {
                    Activator.CreateInstance(t);
                    sb.AppendLine($"OK    {t.Name}");
                }
                catch (Exception ex)
                {
                    failed++;
                    sb.AppendLine($"FAIL  {t.Name}");
                    AppendException(sb, ex);
                }
            }

            try
            {
                Activator.CreateInstance(asm.GetType("MCModCoder.MainWindow")!);
                sb.AppendLine("OK    MainWindow（构造）");
            }
            catch (Exception ex)
            {
                failed++;
                sb.AppendLine("FAIL  MainWindow（构造）");
                AppendException(sb, ex);
            }

            SmokeRecipeEditorPages(asm, sb, ref failed);

            sb.AppendLine(failed == 0 ? "== 全部通过 ==" : $"== {failed} 个失败 ==");
        }
        catch (Exception ex)
        {
            sb.AppendLine("冒烟流程自身异常：");
            AppendException(sb, ex);
        }

        try
        {
            File.WriteAllText(resultPath, sb.ToString(), Encoding.UTF8);
        }
        catch { }
    }

    /// <summary>
    /// 深入冒烟：把配方编辑器的 12 种配方类型逐个真实构建一遍。
    /// 页面构造通过不等于编辑器可用——BuildEditor 会按类型动态生成控件，
    /// 模组机器/仪式/自定义这类分支曾长期没有任何渲染路径，必须单独验证。
    /// </summary>
    private static void SmokeRecipeEditorPages(System.Reflection.Assembly asm, StringBuilder sb, ref int failed)
    {
        var viewType = asm.GetType("MCModCoder.Modules.RecipeEditorView");
        if (viewType == null) { sb.AppendLine("SKIP  未找到 RecipeEditorView"); return; }

        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var currentField = viewType.GetField("_current", flags);
        var build = viewType.GetMethod("BuildEditor", flags);
        var validate = viewType.GetMethod("Validate", flags);
        if (currentField == null || build == null) { sb.AppendLine("SKIP  配方编辑器缺少可探测的私有成员"); return; }

        object? view = null;
        try { view = Activator.CreateInstance(viewType); }
        catch (Exception ex)
        {
            failed++;
            sb.AppendLine("FAIL  配方编辑器实例化");
            AppendException(sb, ex);
            return;
        }

        var samples = new List<(string Label, Core.Models.RecipeDefinition Recipe)>();
        foreach (var ty in Enum.GetValues<Core.Models.RecipeType>())
            samples.Add(($"配方编辑器 / {ty}", BuildSampleRecipe(ty)));

        // 多阶段模板走的是另一套编辑器（阶段列表），单独覆盖
        var staged = BuildSampleRecipe(Core.Models.RecipeType.Ritual);
        staged.SchemaId = "mcmcoder:stages";
        staged.MachineInputs.Clear();
        staged.Stages.Add(new Core.Models.RecipeStage
        {
            Note = "第一阶段：压制",
            Inputs = { new Core.Models.RecipeStack { Item = "minecraft:iron_ingot", Count = 2 } },
            Outputs = { new Core.Models.ResultSpec { Item = "create:iron_sheet" } }
        });
        staged.Stages.Add(new Core.Models.RecipeStage
        {
            Note = "第二阶段：组装",
            Inputs = { new Core.Models.RecipeStack { Item = "create:iron_sheet" } },
            Outputs = { new Core.Models.ResultSpec { Item = "yourmod:piggy_cat" } }
        });
        samples.Add(("配方编辑器 / 多阶段（猪咪）", staged));

        foreach (var (label, recipe) in samples)
        {
            try
            {
                currentField.SetValue(view, recipe);
                build.Invoke(view, null);
                try { validate?.Invoke(view, new object[] { false }); } catch { /* 校验面板不影响渲染结论 */ }
                sb.AppendLine($"OK    {label}");
            }
            catch (Exception ex)
            {
                failed++;
                sb.AppendLine($"FAIL  {label}");
                AppendException(sb, ex);
            }
        }
    }

    /// <summary>为每种配方类型造一份"有内容"的样例，确保渲染到真实数据分支</summary>
    private static Core.Models.RecipeDefinition BuildSampleRecipe(Core.Models.RecipeType ty)
    {
        var r = new Core.Models.RecipeDefinition
        {
            Id = "smoke:sample",
            Type = ty,
            Category = "常规",
            Result = new Core.Models.ResultSpec { Item = "minecraft:diamond", Count = 2 }
        };
        switch (ty)
        {
            case Core.Models.RecipeType.CraftingShaped:
                r.Pattern = new List<string> { "XX ", "## ", "   " };
                r.Key["X"] = new Core.Models.IngredientSpec { Item = "minecraft:iron_ingot" };
                r.Key["#"] = new Core.Models.IngredientSpec { Tag = "#minecraft:planks" };
                break;
            case Core.Models.RecipeType.CraftingShapeless:
                r.ShapelessIngredients.Add(new Core.Models.IngredientSpec { Item = "minecraft:stick" });
                r.ShapelessIngredients.Add(new Core.Models.IngredientSpec { Tag = "#minecraft:planks" });
                break;
            case Core.Models.RecipeType.Smelting:
            case Core.Models.RecipeType.Blasting:
            case Core.Models.RecipeType.Smoking:
            case Core.Models.RecipeType.CampfireCooking:
            case Core.Models.RecipeType.Stonecutting:
                r.Ingredient = new Core.Models.IngredientSpec { Item = "minecraft:iron_ore" };
                break;
            case Core.Models.RecipeType.Smithing:
                r.Template = new Core.Models.IngredientSpec { Item = "minecraft:netherite_upgrade_smithing_template" };
                r.Base = new Core.Models.IngredientSpec { Item = "minecraft:diamond_pickaxe" };
                r.Addition = new Core.Models.IngredientSpec { Item = "minecraft:netherite_ingot" };
                break;
            case Core.Models.RecipeType.Brewing:
                r.Ingredient = new Core.Models.IngredientSpec { Item = "minecraft:nether_wart" };
                r.BrewingBase = new Core.Models.IngredientSpec { Item = "minecraft:potion" };
                break;
            case Core.Models.RecipeType.Machine:
                // 必须带 SchemaId，否则走的是「未选模板」分支，摸不到 schema 驱动的字段
                r.SchemaId = "create:crushing";
                r.ProcessTime = 120;
                r.MachineInputs.Add(new Core.Models.RecipeStack { Item = "minecraft:iron_ingot", Count = 2 });
                r.MachineInputs.Add(new Core.Models.RecipeStack { Tag = "#minecraft:coals", Count = 1 });
                r.MachineOutputs.Add(new Core.Models.ResultSpec { Item = "create:crushed_iron", Count = 1 });
                r.MachineOutputs.Add(new Core.Models.ResultSpec { Item = "create:iron_dust", Count = 1, Chance = 0.25 });
                break;
            case Core.Models.RecipeType.Ritual:
                r.SchemaId = "thaumcraft:infusion";
                r.Research = "BASE";
                r.Aspects["ignis"] = 8;
                r.Aspects["terra"] = 4;
                r.MachineInputs.Add(new Core.Models.RecipeStack { Item = "minecraft:iron_ingot" });
                r.MachineInputs.Add(new Core.Models.RecipeStack { Item = "minecraft:gold_ingot", Count = 4 });
                r.MachineOutputs.Add(new Core.Models.ResultSpec { Item = "thaumcraft:thaumium_ingot" });
                break;
            case Core.Models.RecipeType.Custom:
                r.CustomType = "ars_nouveau:imbuement";
                r.ExtraJson = "{\n  \"input\": { \"item\": \"minecraft:gold_ingot\" },\n  \"output\": { \"item\": \"yourmod:gold_dust\", \"count\": 2 }\n}";
                break;
        }
        return r;
    }

    /// <summary>展开异常链（含内部异常与关键堆栈）</summary>
    private static void AppendException(StringBuilder sb, Exception ex)
    {
        var cur = (Exception?)ex;
        int level = 0;
        while (cur != null)
        {
            sb.AppendLine($"  [{level}] {cur.GetType().FullName}: {cur.Message}");
            if (cur.StackTrace is { } st)
                foreach (var line in st.Split('\n').Take(8))
                    sb.AppendLine("        " + line.Trim());
            cur = cur.InnerException;
            level++;
        }
    }
}

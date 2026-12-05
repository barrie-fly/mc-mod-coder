using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MCModCoder.Core.Models;
using MCModCoder.Core.Serialization;
using MCModCoder.Core.Services;
using Microsoft.Win32;

namespace MCModCoder.Modules;

public partial class DevEnvView : UserControl
{
    private readonly DispatcherTimer _wizardSync = new() { Interval = TimeSpan.FromMilliseconds(300) };

    public DevEnvView()
    {
        InitializeComponent();
        foreach (var v in McVersions.Supported)
            WizVersion.Items.Add(v.Version);
        WizVersion.SelectedItem = "1.20.1";   // 默认 1.20.1（版本列表现为全版本，不能用固定索引）
        _wizardSync.Tick += (_, _) => SyncModId();
        AppContext.ProjectChanged += RefreshSettings;
        // 定时器与静态事件都必须在视图卸载时释放：否则视图被移除后仍每 300ms 轮询，
        // 且 ProjectChanged 会长期持有本控件（导航频繁切换时累积为内存泄漏）
        Loaded += (_, _) =>
        {
            // 幂等订阅：视图被反复挂载/卸载时不会重复注册，也不会漏订阅
            AppContext.ProjectChanged -= RefreshSettings;
            AppContext.ProjectChanged += RefreshSettings;
            _wizardSync.Start();
            RefreshSettings();
        };
        Unloaded += (_, _) =>
        {
            _wizardSync.Stop();
            AppContext.ProjectChanged -= RefreshSettings;
        };
    }

    /// <summary>模组 ID 跟随项目名（用户未手改时）</summary>
    private bool _modIdTouched;
    /// <summary>程序化同步 Mod ID 期间抑制 TextChanged，避免误判为用户手改</summary>
    private bool _syncingModId;

    private void SyncModId()
    {
        if (_modIdTouched || WizName == null) return;
        _syncingModId = true;
        WizModId.Text = WizName.Text.ToLowerInvariant().Replace(" ", "_");
        _syncingModId = false;
        if (string.IsNullOrEmpty(WizPackage.Text) || WizPackage.Text.StartsWith("com.example."))
            WizPackage.Text = "com.example." + WizModId.Text;
    }

    private void WizModId_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_syncingModId) _modIdTouched = true;
    }

    public void ShowWizardTab()
    {
        // 由主窗口「新建项目」按钮调用
        try { WizName.Focus(); } catch { }
    }

    private void WizDir_TextChanged(object sender, TextChangedEventArgs e) { }

    private void WizVersion_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (WizVersion.SelectedItem is not string ver) return;
        var info = McVersions.Find(ver);
        WizLoader.Items.Clear();
        foreach (var l in McVersions.LoadersFor(ver))
            WizLoader.Items.Add(l);
        WizLoader.SelectedIndex = 0;
        WizJavaLabel.Text = "Java: " + (info?.JavaVersion ?? "17");
    }

    private void WizBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择项目目录（将在此生成工程）" };
        if (dlg.ShowDialog() != true) return;
        string name = string.IsNullOrWhiteSpace(WizName.Text) ? "MyMod" : WizName.Text;
        WizDir.Text = Path.Combine(dlg.FolderName, name);
    }

    private void CreateProject_Click(object sender, RoutedEventArgs e)
    {
        string name = WizName.Text.Trim();
        string dir = WizDir.Text.Trim();
        if (name.Length == 0) { MessageBox.Show("请输入项目名称。"); return; }
        // 项目名会作为 <名称>.mcmproj.json 的文件名，含 Windows 非法字符时会在保存项目时崩溃
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show("项目名称不能包含 \\ / : * ? \" < > | 等文件名非法字符。", "输入校验",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (dir.Length == 0)
        {
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MCModCoder", name);
            WizDir.Text = dir;
        }
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
        {
            var r = MessageBox.Show($"目录 {dir}\n已存在文件，仍要在此创建项目吗？", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }

        // 输入校验：模组 ID / Java 包名格式（避免生成无法构建的工程）
        string modid = WizModId.Text.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(modid, @"^[a-z][a-z0-9_]{1,63}$"))
        {
            MessageBox.Show("模组 ID 无效：需以小写字母开头，仅含小写字母、数字、下划线，长度 2-64。\n例如：mymod",
                "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string package = WizPackage.Text.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(package, @"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)*$"))
        {
            MessageBox.Show("Java 包名无效：应形如 com.example.mymod（每段以字母或下划线开头，仅含字母/数字/下划线）。",
                "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 新建项目会替换当前项目上下文，先确认旧项目代码已保存
        if (Window.GetWindow(this) is MainWindow mw && !mw.ConfirmDiscardCodeChanges()) return;

        var p = new McProject
        {
            Name = name,
            ModId = modid,
            McVersion = (string?)WizVersion.SelectedItem ?? "1.20.1",
            ModLoader = (string?)WizLoader.SelectedItem ?? "Forge",
            Package = package,
            Author = WizAuthor.Text.Trim(),
            Description = WizDesc.Text.Trim(),
            ProjectDir = dir,
            Build = { JavaVersion = McVersions.Find((string?)WizVersion.SelectedItem ?? "1.20.1")?.JavaVersion ?? "17" }
        };
        try
        {
            SetLog($"正在生成项目脚手架：{dir} …");
            var files = TemplateGenerator.Generate(p);
            AppContext.OpenProject(p);
            SetLog($"✔ 已生成 {files.Count} 个文件：\n  " + string.Join("\n  ", files.Take(12)) +
                   (files.Count > 12 ? $"\n  … 共 {files.Count} 个" : ""));
            SetLog("\n下一步建议：\n  1. 在「物品图像设计」中绘制纹理 → 生成资源包\n  2. 在「配方设置」中创建配方 → 导出数据包\n  3. 在「代码编写」中编写逻辑 → 一键构建\n  4. 在「测试工具」中部署运行并分析日志");
            MessageBox.Show($"项目「{p.Name}」创建成功！\n共生成 {files.Count} 个文件。", "创建完成",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("创建失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ================= 项目设置 =================
    private TextBox? _nameBox, _pkgBox, _authorBox, _descBox, _javaBox;
    private ComboBox? _verBox, _loaderBox;

    private void RefreshSettings()
    {
        SettingsPanel.Children.Clear();
        var p = AppContext.CurrentProject;
        if (p == null)
        {
            SettingsPanel.Children.Add(new TextBlock
            {
                Text = "尚未打开项目。请先创建或打开项目。",
                Foreground = (System.Windows.Media.Brush)FindResource("TextDimBrush")
            });
            return;
        }

        void AddRow(string label, FrameworkElement editor)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            var lbl = new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(lbl);
            sp.Children.Add(editor);
            SettingsPanel.Children.Add(sp);
        }

        _nameBox = new TextBox { Width = 260, Text = p.Name };
        _pkgBox = new TextBox { Width = 260, Text = p.Package };
        _authorBox = new TextBox { Width = 260, Text = p.Author };
        _descBox = new TextBox { Width = 420, Text = p.Description };
        var dirBox = new TextBox { Width = 420, Text = p.ProjectDir, IsReadOnly = true };
        _verBox = new ComboBox { Width = 140 };
        foreach (var v in McVersions.Supported) _verBox.Items.Add(v.Version);
        _verBox.SelectedItem = p.McVersion;
        _loaderBox = new ComboBox { Width = 140 };
        _javaBox = new TextBox { Width = 80, Text = p.Build.JavaVersion, TextAlignment = TextAlignment.Center };

        void SyncLoaders()
        {
            string? v = _verBox!.SelectedItem as string;
            _loaderBox!.Items.Clear();
            foreach (var l in McVersions.LoadersFor(v ?? "1.20.1")) _loaderBox.Items.Add(l);
            _loaderBox.SelectedItem = p.ModLoader;
            _javaBox!.Text = McVersions.Find(v ?? "1.20.1")?.JavaVersion ?? "17";
        }
        _verBox.SelectionChanged += (_, _) => SyncLoaders();
        SyncLoaders();

        AddRow("项目名称", _nameBox);
        AddRow("Java 包名", _pkgBox);
        AddRow("作者", _authorBox);
        AddRow("项目目录", dirBox);
        AddRow("Minecraft 版本", _verBox);
        AddRow("模组加载器", _loaderBox);
        AddRow("Java 版本", _javaBox);

        SettingsPanel.Children.Add(new TextBlock { Text = "依赖管理", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) });
        var depGrid = new DataGrid { Height = 180, ItemsSource = p.Dependencies };
        depGrid.Columns.Add(new DataGridTextColumn { Header = "Group:Artifact:Version", Binding = new System.Windows.Data.Binding("Coordinate"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        depGrid.Columns.Add(new DataGridTextColumn { Header = "Scope", Binding = new System.Windows.Data.Binding("Scope"), Width = 120 });
        SettingsPanel.Children.Add(depGrid);

        var depBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var coordBox = new TextBox { Width = 330, Text = "net.example:lib:1.0.0" };
        var scopeBox = new ComboBox { Width = 130, ItemsSource = new[] { "implementation", "compileOnly", "runtimeOnly" }, SelectedIndex = 0 };
        depBtns.Children.Add(coordBox);
        depBtns.Children.Add(scopeBox);
        var addBtn = new Button { Content = "添加依赖", Margin = new Thickness(8, 0, 0, 0) };
        addBtn.Click += (_, _) =>
        {
            var parts = coordBox.Text.Split(':');
            if (parts.Length != 3) { MessageBox.Show("坐标格式：group:artifact:version"); return; }
            p.Dependencies.Add(new DependencyEntry
            { GroupId = parts[0].Trim(), Artifact = parts[1].Trim(), Version = parts[2].Trim(), Scope = (string?)scopeBox.SelectedItem ?? "implementation" });
            depGrid.Items.Refresh();
        };
        var delBtn = new Button { Content = "删除选中", Margin = new Thickness(8, 0, 0, 0) };
        delBtn.Click += (_, _) =>
        {
            if (depGrid.SelectedItem is DependencyEntry d) p.Dependencies.Remove(d);
            depGrid.Items.Refresh();
        };
        depBtns.Children.Add(addBtn);
        depBtns.Children.Add(delBtn);
        SettingsPanel.Children.Add(depBtns);
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var p = AppContext.CurrentProject;
        if (p == null || _nameBox == null) { MessageBox.Show("请先打开项目。"); return; }

        // 设置页此前不做任何校验（只有新建向导校验）：项目名会变成 <名称>.mcmproj.json 的文件名，
        // 包名会直接写进 package 语句与源码目录，非法值会导致保存抛异常或生成无法编译的工程。
        string newName = _nameBox.Text.Trim();
        if (newName.Length == 0)
        {
            MessageBox.Show("项目名称不能为空。", "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show("项目名称不能包含 \\ / : * ? \" < > | 等文件名非法字符。", "输入校验",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string newPkg = _pkgBox!.Text.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(newPkg,
                @"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)*$"))
        {
            MessageBox.Show("Java 包名无效：应形如 com.example.mymod（每段以字母或下划线开头，仅含字母/数字/下划线）。",
                "输入校验", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string newJava = _javaBox!.Text.Trim();
        if (!int.TryParse(newJava, out var javaVer) || javaVer < 8 || javaVer > 99)
        {
            MessageBox.Show("Java 版本应为 8~99 之间的整数（如 8、17、21）。", "输入校验",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // 项目文件名由 Name 推导：改名后旧文件会留在磁盘上，之后再打开它会得到一份旧项目
        string oldName = p.Name;
        string oldProjectFile = p.ProjectFilePath;

        p.Name = newName;
        p.Package = newPkg;
        p.Author = _authorBox!.Text.Trim();
        p.Description = _descBox!.Text;
        p.McVersion = (string?)_verBox!.SelectedItem ?? p.McVersion;
        p.ModLoader = (string?)_loaderBox!.SelectedItem ?? p.ModLoader;
        p.Build.JavaVersion = newJava;
        p.ModifiedAt = DateTime.Now;
        try
        {
            TemplateGenerator.Generate(p);   // 重新生成配置文件（保留用户源码）
            if (!string.Equals(oldName, newName, StringComparison.Ordinal) &&
                !string.Equals(oldProjectFile, p.ProjectFilePath, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(oldProjectFile); } catch { /* 旧文件占用时保留，不阻断保存 */ }
            }
            AppContext.PushRecent(p.ProjectFilePath, p.Name);
            AppContext.SetStatus("✔ 项目设置已保存，build.gradle 等配置已按新设置重新生成。");
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存失败：" + ex.Message);
        }
    }

    // ================= 构建 =================
    private bool _building;   // 构建进行中（防重复点击）
    private CancellationTokenSource? _buildCts;
    private void SetLog(string text) => BuildLog.AppendText(text + "\n");

    /// <summary>停止构建：取消等待并终止 Gradle 进程树。</summary>
    private void StopBuild_Click(object sender, RoutedEventArgs e)
    {
        if (!_building) return;
        _buildCts?.Cancel();
        SetLog("⏹ 正在停止构建…");
    }

    private async void Build_Click(object sender, RoutedEventArgs e)
    {
        if (_building) return;
        var p = AppContext.CurrentProject;
        if (p == null) { MessageBox.Show("请先打开项目。"); return; }
        _building = true;
        BtnBuild.IsEnabled = false;
        BtnStopBuild.IsEnabled = true;
        BtnBuild.Content = "⏳ 构建中…";
        // 令牌源生命周期与方法同长：构建结束才释放，避免用户中途「停止」时访问已释放对象
        var cts = new CancellationTokenSource();
        _buildCts = cts;
        try
        {
            BuildLog.Clear();
            SetLog($"[{DateTime.Now:HH:mm:ss}] 开始构建 {p.Name}（{p.McVersion} / {p.ModLoader}）…");
            if (!ProjectBuilder.HasWrapper(p))
                SetLog("未检测到 gradlew.bat：本次使用内置构建（产出资源/元数据 jar，不含已编译字节码）。点「⚙ 补齐 Gradle Wrapper」可切换到真实构建。");

            var outcome = await ProjectBuilder.BuildAsync(p, LogThreadSafe, cts.Token).ConfigureAwait(true);

            if (outcome.Success)
            {
                SetLog($"✔ {outcome.Message}");
                SetLog($"  产物：{outcome.RelativeJarPath(p)}（{SafeSize(outcome.JarPath)}）");
                AppContext.SetStatus("构建成功：" + Path.GetFileName(outcome.JarPath ?? ""));
            }
            else
            {
                SetLog($"✖ {outcome.Message}");
                foreach (var line in outcome.LogTail) SetLog("  | " + line);
                AppContext.SetStatus("构建失败：" + outcome.Message);
            }

            if (RunClientCheck.IsChecked == true)
                await RunClientAsync(p, cts.Token).ConfigureAwait(true);

            SetLog($"[{DateTime.Now:HH:mm:ss}] 构建流程结束。");
        }
        catch (OperationCanceledException)
        {
            SetLog($"⏹ 构建已停止（{DateTime.Now:HH:mm:ss}）。");
            AppContext.SetStatus("构建已停止");
        }
        catch (Exception ex)
        {
            SetLog($"✖ 构建过程出现异常：{ex.Message}\n（详细排查可查看「测试工具」模块的日志分析）");
            AppContext.SetStatus("构建失败：" + ex.Message);
        }
        finally
        {
            _buildCts = null;
            _building = false;
            BtnBuild.IsEnabled = true;
            BtnStopBuild.IsEnabled = false;
            BtnBuild.Content = "🔨 一键构建";
            cts.Dispose();
        }
    }

    /// <summary>构建回调来自线程池，写日志必须切回 UI 线程</summary>
    private void LogThreadSafe(string line)
    {
        if (Dispatcher.CheckAccess()) SetLog(line);
        else Dispatcher.BeginInvoke(() => SetLog(line));
    }

    private static string SafeSize(string? path)
    {
        try { return path != null && File.Exists(path) ? $"{new FileInfo(path).Length / 1024.0:F1} KB" : "文件缺失"; }
        catch { return "大小未知"; }
    }

    /// <summary>构建后启动客户端：真实构建走 gradlew runClient；内置构建明确说明无法启动，不做假动作</summary>
    private async Task RunClientAsync(McProject p, CancellationToken ct)
    {
        if (!ProjectBuilder.HasWrapper(p))
        {
            SetLog("ℹ 已跳过「启动游戏客户端」：内置构建不含已编译字节码；需先补齐 Gradle Wrapper 并安装 JDK。");
            return;
        }

        SetLog("\n[启动] 执行 gradlew runClient（首次会下载依赖，耗时较长）…");
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{Path.Combine(p.ProjectDir, "gradlew.bat")}\" runClient",
            WorkingDirectory = p.ProjectDir,
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        if (proc == null) { SetLog("✖ 无法启动客户端进程。"); return; }
        proc.OutputDataReceived += (_, ev) => { if (ev.Data != null) LogThreadSafe("[client] " + ev.Data); };
        proc.ErrorDataReceived += (_, ev) => { if (ev.Data != null) LogThreadSafe("[client][stderr] " + ev.Data); };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 连同 cmd → gradle → java 子进程一起结束，避免残留占用构建目录
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        SetLog(proc.ExitCode == 0 ? "✔ 客户端进程已退出。" : $"✖ 客户端进程退出码 {proc.ExitCode}。");
    }

    /// <summary>补齐 Gradle Wrapper：写入 gradlew.bat 与 gradle-wrapper.properties；本机有 gradle 时顺带生成 wrapper jar</summary>
    private async void FixWrapper_Click(object sender, RoutedEventArgs e)
    {
        var p = AppContext.CurrentProject;
        if (p == null) { MessageBox.Show("请先打开项目。"); return; }
        if (_building) { MessageBox.Show("构建进行中，请先等待完成或停止。"); return; }

        try
        {
            var result = await Task.Run(() => ProjectBuilder.EnsureWrapper(p, LogThreadSafe)).ConfigureAwait(true);
            SetLog((result.HasWrapperJar ? "✔ " : "⚠ ") + result.Message);
            AppContext.SetStatus(result.HasWrapperJar ? "Gradle Wrapper 已就绪，可执行真实构建" : "已写入 Wrapper 脚本，仍缺 gradle-wrapper.jar");
        }
        catch (Exception ex)
        {
            SetLog("✖ 补齐 Gradle Wrapper 失败：" + ex.Message);
        }
    }

    private void PackModpack_Click(object sender, RoutedEventArgs e)
    {
        var p = AppContext.CurrentProject;
        if (p == null) { MessageBox.Show("请先打开项目。"); return; }
        try
        {
            string outDir = Path.Combine(p.ProjectDir, "modpack");
            Directory.CreateDirectory(outDir);
            int n = 0;
            // 资源包
            var texDir = AppContext.DirTextures(p);
            if (Directory.Exists(texDir))
            {
                var textures = Directory.GetFiles(texDir, "*.png")
                    .Select(f => ("item/" + Path.GetFileNameWithoutExtension(f), File.ReadAllBytes(f))).ToList();
                if (textures.Count > 0)
                {
                    var ver = McVersions.Find(p.McVersion);
                    n += ResourcePackExporter.Generate(Path.Combine(outDir, "resourcepack"),
                        p.ModId.ToLowerInvariant(), ver?.PackFormat ?? 15, textures).Count;
                }
            }
            // 数据包
            var recipeDir = AppContext.DirRecipes(p);
            if (Directory.Exists(recipeDir) && Directory.GetFiles(recipeDir, "*.json").Length > 0)
            {
                var recipes = Directory.GetFiles(recipeDir, "*.json")
                    .Select(f =>
                    {
                        // 工作台保存的是 { app, recipe } 包装格式，需先取出 recipe 再解析；
                        // 直接整段解析会得到"无图案的有序合成"这种错误配方。
                        var text = File.ReadAllText(f);
                        try
                        {
                            var node = System.Text.Json.Nodes.JsonNode.Parse(text);
                            if (node is System.Text.Json.Nodes.JsonObject root &&
                                root["recipe"] is System.Text.Json.Nodes.JsonObject wrapped)
                                text = wrapped.ToJsonString();
                        }
                        catch { }
                        return RecipeJsonSerializer.FromJson(Path.GetFileNameWithoutExtension(f), text);
                    })
                    .Where(r => r != null).Cast<Core.Models.RecipeDefinition>().ToList();
                if (recipes.Count() > 0)
                {
                    var ver = McVersions.Find(p.McVersion);
                    n += RecipeJsonSerializer.ExportToDatapack(recipes, Path.Combine(outDir, "datapack"),
                        p.ModId.ToLowerInvariant(), ver?.DataPackFormat ?? 15).Count;
                }
            }
            // 模组清单
            File.WriteAllText(Path.Combine(outDir, "modlist.txt"),
                $"# {p.Name} 整合包清单\n# MC {p.McVersion} / {p.ModLoader}\n模组本体: {p.ModId}-1.0.0.jar\n\n依赖:\n" +
                string.Join("\n", p.Dependencies.Select(d => d.Coordinate)));
            n++;
            SetLog($"✔ 整合包内容已生成到 {outDir}（{n} 个文件）。可直接压缩分发。");
        }
        catch (Exception ex)
        {
            MessageBox.Show("打包失败：" + ex.Message);
        }
    }

    private void DeployTest_Click(object sender, RoutedEventArgs e)
    {
        // 直接跳转到「测试工具」，不再让按钮停留在"告诉你去别处"的死胡同
        if (Window.GetWindow(this) is MCModCoder.MainWindow main)
        {
            main.NavigateTo("test");
            AppContext.SetStatus("已进入「测试工具」：设置游戏 mods 目录后点击「部署模组（复制到 mods）」。");
        }
    }
}

using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MCModCoder.Core.Models;
using MCModCoder.Core.IO;
using MCModCoder.Core.Serialization;
using MCModCoder.Core.Validation;

namespace MCModCoder.Modules;

public class RecipeListItem
{
    public RecipeDefinition Recipe { get; init; } = null!;
    public string Id => string.IsNullOrEmpty(Recipe.Id) ? "(未命名)" : Recipe.Id;
    public string TypeDisplay => Recipe.Type.DisplayName();
    public string CategoryDisplay => Recipe.Category;
}

public class ValidationItemVm
{
    public string Badge { get; set; } = "";
    public string Message { get; set; } = "";
    public string Suggestion { get; set; } = "";
}

public partial class RecipeEditorView : UserControl
{
    private readonly ObservableCollection<RecipeListItem> _all = new();
    private RecipeDefinition? _current;
    private bool _building;

    public RecipeEditorView()
    {
        InitializeComponent();
        RecipeList.ItemsSource = _all;
        foreach (var c in new[] { "全部", "常规", "工具与武器", "食物", "矿物冶炼", "建筑方块", "魔法物品" })
            CategoryFilter.Items.Add(c);
        CategoryFilter.SelectedIndex = 0;
        AppContext.ProjectChanged += LoadFromProject;
        Loaded += (_, _) => LoadFromProject();
        BuildEditor();
    }

    // ============ 数据 ============
    private void LoadFromProject()
    {
        _all.Clear();
        var p = AppContext.CurrentProject;
        if (p == null) { ApplyFilter(); return; }
        var dir = AppContext.DirRecipes(p);
        string[] files;
        try { files = Directory.GetFiles(dir, "*.json"); }
        catch { files = Array.Empty<string>(); }   // 目录不可访问时按空处理
        int broken = 0;
        foreach (var file in files)
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file));
                if (node is not JsonObject root) { broken++; continue; }
                string cat = "常规", desc = "";
                JsonNode? data = root;
                if (root["recipe"] is JsonObject wrapped)
                {
                    cat = root["app"]?["category"]?.GetValue<string>() ?? "常规";
                    desc = root["app"]?["description"]?.GetValue<string>() ?? "";
                    data = wrapped;
                }
                var r = RecipeJsonSerializer.FromJson(Path.GetFileNameWithoutExtension(file), data!.ToJsonString());
                if (r != null) { r.Category = cat; r.Description = desc; _all.Add(new RecipeListItem { Recipe = r }); }
                else broken++;
            }
            catch { broken++; /* 跳过坏文件 */ }
        }
        if (broken > 0)
            AppContext.SetStatus($"⚠ 配方库中有 {broken} 个 JSON 文件无法解析（格式损坏），已跳过。文件位于：{dir}");
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string cat = CategoryFilter.SelectedItem as string ?? "全部";
        string kw = SearchBox.Text?.Trim() ?? "";
        var filtered = _all.Where(it =>
            (cat == "全部" || it.Recipe.Category == cat) &&
            (kw.Length == 0 ||
             it.Recipe.Id.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
             it.Recipe.Category.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
             it.Recipe.Result.Item.Contains(kw, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        RecipeList.ItemsSource = new ObservableCollection<RecipeListItem>(filtered);
        ListCountText.Text = $"{filtered.Count} / {_all.Count} 个配方";
    }

    private void Filter_Changed(object sender, EventArgs e) { if (SearchBox != null) ApplyFilter(); }

    private void NewRecipe_Click(object sender, RoutedEventArgs e)
    {
        string modid = AppContext.CurrentProject?.ModId.ToLowerInvariant() ?? "mymod";
        var r = new RecipeDefinition { Id = $"{modid}:new_recipe_{_all.Count + 1}" };
        var item = new RecipeListItem { Recipe = r };
        _all.Add(item);
        // 先重建筛选列表再选中：原实现先 `ItemsSource = _all` 再 ApplyFilter()，
        // ApplyFilter 会整体替换 ItemsSource 并清空选中项，导致新建后编辑器立刻回到「未选择」状态。
        SearchBox.Text = "";
        CategoryFilter.SelectedIndex = 0;
        ApplyFilter();
        RecipeList.SelectedItem = item;
        RecipeList.ScrollIntoView(item);
    }

    private void DelRecipe_Click(object sender, RoutedEventArgs e)
    {
        if (RecipeList.SelectedItem is not RecipeListItem it) return;
        // 删除前确认 + 同步清理已保存到项目的 JSON 文件（否则重进模块配方会"复活"）
        bool fileDeleted = false;
        var p = AppContext.CurrentProject;
        if (p != null && !string.IsNullOrWhiteSpace(it.Recipe.Id))
        {
            var raw = it.Recipe.Id.Contains(':') ? it.Recipe.Id.Split(':', 2)[1] : it.Recipe.Id;
            var invalidChars = Path.GetInvalidFileNameChars();
            var safeName = new string(raw.Select(c => invalidChars.Contains(c) ? '_' : c).ToArray()).Trim();
            var file = Path.Combine(AppContext.DirRecipes(p), safeName + ".json");
            if (File.Exists(file))
            {
                var r = MessageBox.Show($"配方「{it.Id}」已保存到项目配方库，删除将同时移除文件：\n{file}\n\n确定删除吗？",
                    "删除配方", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (r != MessageBoxResult.Yes) return;
                try { File.Delete(file); fileDeleted = true; } catch { /* 文件占用时仅从列表移除 */ }
            }
            else
            {
                var r = MessageBox.Show($"确定删除配方「{it.Id}」吗？", "删除配方",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;
            }
        }
        _all.Remove(it);
        if (_current == it.Recipe) { _current = null; BuildEditor(); }
        ApplyFilter();
        if (fileDeleted) AppContext.SetStatus($"配方「{it.Id}」已删除（含项目文件）。");
    }

    private void RecipeSelected_Changed(object sender, SelectionChangedEventArgs e)
    {
        _current = (RecipeList.SelectedItem as RecipeListItem)?.Recipe;
        BuildEditor();
        Validate(false);
    }

    private void RefreshListText()
    {
        if (RecipeList.SelectedItem is RecipeListItem it)
            RecipeList.Items.Refresh();
    }

    // ============ 编辑器构建（按类型动态生成） ============

    private void BuildEditor()
    {
        _building = true;
        EditorPanel.Children.Clear();
        if (_current == null)
        {
            EditorPanel.Children.Add(new TextBlock
            {
                Text = "← 在左侧新建或选择一个配方开始编辑。\n支持：有序/无序合成、熔炉/高炉/烟熏/篝火、切石机、锻造台、酿造台，\n以及模组机器处理、模组魔法仪式（按目标模组的配方模板导出）、任意自定义模组配方（原样 JSON）。",
                Foreground = (Brush)FindResource("TextDimBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4)
            });
            _building = false;
            return;
        }
        var r = _current;

        // 基本：类型 / ID / 分类
        var typeCombo = new ComboBox { Width = 240 };
        foreach (RecipeType t in Enum.GetValues<RecipeType>()) typeCombo.Items.Add(t.DisplayName());
        typeCombo.SelectedIndex = (int)r.Type;
        typeCombo.SelectionChanged += (_, _) =>
        {
            if (_building || typeCombo.SelectedIndex < 0) return;
            r.Type = (RecipeType)typeCombo.SelectedIndex;
            // 类型切换后原模板多半不再适用：机器/仪式之间互切一律清空，避免导出错结构
            if (r.Type.IsModded())
            {
                if (ModRecipeSchemas.Find(r.SchemaId)?.Kind != r.Type) r.SchemaId = "";
                // 原版风格的「单产物 + 默认石頭」与模组模板不兼容，切过来时清空，避免凭空导出产物
                r.Result = new ResultSpec { Item = "" };
            }
            RefreshListText();
            BuildEditor();
        };

        var idBox = new TextBox { Text = r.Id, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        idBox.TextChanged += (_, _) => { if (!_building) { r.Id = idBox.Text.Trim(); RefreshListText(); } };

        var catBox = new TextBox { Text = r.Category, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        catBox.TextChanged += (_, _) => { if (!_building) { r.Category = catBox.Text.Trim(); RefreshListText(); } };

        EditorPanel.Children.Add(Wrap("配方类型", typeCombo));
        EditorPanel.Children.Add(Wrap("配方 ID（命名空间:路径）", idBox));
        EditorPanel.Children.Add(Wrap("分类", catBox));

        if (r.Type.IsModded())
        {
            // 模组配方：材料/产物/附加字段全部由模板决定
            var host = new StackPanel();
            BuildModdedEditor(host, r);
            EditorPanel.Children.Add(host);
        }
        else
        {
            // 分区：输入区
            var inputPanel = new StackPanel();
            EditorPanel.Children.Add(new TextBlock { Text = "材料", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) });

            if (r.Type == RecipeType.CraftingShaped)
            {
                inputPanel.Children.Add(BuildSlotGrid(3, 3, r, shaped: true));
            }
            else if (r.Type == RecipeType.CraftingShapeless)
            {
                inputPanel.Children.Add(BuildSlotGrid(3, 3, r, shaped: false));
                inputPanel.Children.Add(new TextBlock
                {
                    Text = "提示：从下方物品面板拖拽到格子；无序合成忽略摆放顺序（最多 9 项）。",
                    Foreground = (Brush)FindResource("TextDimBrush"), FontSize = 11, Margin = new Thickness(0, 6, 0, 0)
                });
            }
            else if (r.Type.IsCooking() || r.Type == RecipeType.Stonecutting)
            {
                inputPanel.Children.Add(IngRow("输入材料 ingredient", r, nameof(r.Ingredient)));
                if (r.Type.IsCooking())
                {
                    var timeBox = NumBox(r.CookingTime, v => r.CookingTime = (int)v, 20, 20000);
                    var xpBox = NumBox((decimal)r.Experience, v => r.Experience = (double)v, 0, 1000);
                    var sp = new StackPanel { Orientation = Orientation.Horizontal };
                    sp.Children.Add(timeBox);
                    sp.Children.Add(new TextBlock { Text = " 刻（cookingtime）   经验 ", VerticalAlignment = VerticalAlignment.Center });
                    sp.Children.Add(xpBox);
                    inputPanel.Children.Add(Wrap("烧炼时间与经验", sp));
                }
            }
            else if (r.Type == RecipeType.Smithing)
            {
                inputPanel.Children.Add(IngRow("锻造模板 template（可选）", r, "Template"));
                inputPanel.Children.Add(IngRow("基础物品 base", r, "Base"));
                inputPanel.Children.Add(IngRow("附加材料 addition", r, "Addition"));
            }
            else if (r.Type == RecipeType.Brewing)
            {
                inputPanel.Children.Add(IngRow("酿造材料 ingredient", r, nameof(r.Ingredient)));
                inputPanel.Children.Add(IngRow("底酒 base（如水瓶）", r, "BrewingBase"));
                inputPanel.Children.Add(Wrap("酿造时间（刻）", NumBox(r.CookingTime, v => r.CookingTime = (int)v, 20, 800)));
            }
            EditorPanel.Children.Add(inputPanel);

            // 产物区
            EditorPanel.Children.Add(new TextBlock { Text = "产物", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) });
            var resultRow = new StackPanel { Orientation = Orientation.Horizontal };
            var resBox = new TextBox { Text = r.Result.Item, Width = 230 };
            resBox.TextChanged += (_, _) => { if (!_building) { r.Result.Item = resBox.Text.Trim(); RefreshListText(); } };
            var cntBox = new TextBox { Text = r.Result.Count.ToString(), Width = 54, Margin = new Thickness(8, 0, 0, 0) };
            cntBox.TextChanged += (_, _) => { if (!_building && int.TryParse(cntBox.Text, out var c)) r.Result.Count = c; };
            resultRow.Children.Add(resBox);
            resultRow.Children.Add(new TextBlock { Text = " ×数量", VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("TextDimBrush") });
            resultRow.Children.Add(cntBox);
            EditorPanel.Children.Add(resultRow);
        }

        // 物品拖拽面板
        EditorPanel.Children.Add(new TextBlock { Text = "物品面板（拖拽到格子 / 点击后点击格子）", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) });
        EditorPanel.Children.Add(BuildPalette());

        EditorPanel.Children.Add(new TextBlock
        {
            Text = "常用原版物品：air, stone, stick, iron_ingot, gold_ingot, diamond, coal, iron_ore…\n也可在物品框中输入任意 ID（如 mymod:ruby）或标签（如 #minecraft:planks）。",
            Foreground = (Brush)FindResource("TextDimBrush"), FontSize = 11, TextWrapping = TextWrapping.Wrap
        });
        _building = false;
    }

    // ============ 模组配方编辑（schema 驱动）============
    /// <summary>
    /// 机器/仪式配方不再手填一个 type 了事：先选目标模组的配方模板（schema），
    /// 再由模板决定要填哪些字段、导出成什么结构。
    /// </summary>
    private void BuildModdedEditor(StackPanel host, RecipeDefinition r)
    {
        var schemas = ModRecipeSchemas.ForKind(r.Type).ToList();
        var combo = new ComboBox { Width = 400, MaxDropDownHeight = 360 };
        combo.Items.Add(new ComboBoxItem { Content = "（未选择 —— 该配方不会被导出）", Tag = null });
        int idx = 0;
        for (int i = 0; i < schemas.Count; i++)
        {
            combo.Items.Add(new ComboBoxItem
            {
                Content = $"{schemas[i].Mod} · {schemas[i].Name}    {schemas[i].Id}",
                Tag = schemas[i]
            });
            if (schemas[i].Id == r.SchemaId) idx = i + 1;
        }
        combo.SelectedIndex = idx;
        combo.SelectionChanged += (_, _) =>
        {
            if (_building) return;
            var picked = (combo.SelectedItem as ComboBoxItem)?.Tag as ModRecipeSchema;
            r.SchemaId = picked?.Id ?? "";
            r.UnsupportedKeys.Clear();
            BuildEditor();      // 模板变化 → 字段随之增减
            Validate(false);
        };
        host.Children.Add(Wrap("配方模板（= 目标模组的 recipe serializer，决定导出字段）", combo));

        var schema = ModRecipeSchemas.Find(r.SchemaId);
        if (schema == null)
        {
            host.Children.Add(new TextBlock
            {
                Text = "未选择模板时，这个配方不会被写入数据包。\n通用结构（ingredients/results…）目标模组并不认识，写出去只会得到一个加载失败的文件，所以这里宁可不导出。",
                Foreground = (Brush)FindResource("TextDimBrush"), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
            return;
        }

        host.Children.Add(new TextBlock
        {
            Text = schema.Mod + " · " + schema.Name + " —— 导出字段：" + string.Join(", ", DescribeFields(schema)),
            Foreground = (Brush)FindResource("TextDimBrush"), FontSize = 11, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        });

        // ---- 材料 ----
        var insBox = MultiBox(FormatStacks(r.MachineInputs), 4);
        insBox.TextChanged += (_, _) =>
        {
            if (_building) return;
            r.MachineInputs = ParseStacks(insBox.Text);
            Validate(false);
        };
        host.Children.Add(Wrap(schema.InputHint, insBox));

        // ---- 产物 / 阶段 ----
        if (schema.HasStages)
        {
            var stageBox = MultiBox(FormatStages(r.Stages), 10, wrap: true, mono: true);
            stageBox.TextChanged += (_, _) =>
            {
                if (_building) return;
                r.Stages = ParseStages(stageBox.Text);
                var first = r.Stages.SelectMany(s => s.Outputs).FirstOrDefault();
                if (first != null) { r.Result = first; RefreshListText(); }
                Validate(false);
            };
            host.Children.Add(Wrap("阶段（每阶段用一行 --- 分隔；> 输入，< 产物，# 阶段说明）", stageBox));
        }
        else
        {
            var outsBox = MultiBox(FormatResults(r.MachineOutputs), 4);
            outsBox.TextChanged += (_, _) =>
            {
                if (_building) return;
                r.MachineOutputs = ParseResults(outsBox.Text);
                var first = r.MachineOutputs.FirstOrDefault();
                if (first != null) { r.Result.Item = first.Item; r.Result.Count = first.Count; RefreshListText(); }
                Validate(false);
            };
            host.Children.Add(Wrap(schema.OutputHint + "：物品ID [x数量] [概率 0.75 或 75%]", outsBox));
        }

        // ---- 模板要求的附加字段 ----
        var extraRow = new StackPanel { Orientation = Orientation.Horizontal };
        bool any = false;

        if (schema.HasTime)
        {
            extraRow.Children.Add(new TextBlock { Text = "处理时间 ", VerticalAlignment = VerticalAlignment.Center });
            extraRow.Children.Add(NumBox(r.ProcessTime, v => { r.ProcessTime = (int)v; Validate(false); }, 1, 1_000_000));
            extraRow.Children.Add(new TextBlock { Text = " 刻   ", VerticalAlignment = VerticalAlignment.Center });
            any = true;
        }
        if (schema.HasEnergy)
        {
            extraRow.Children.Add(new TextBlock { Text = "能量 ", VerticalAlignment = VerticalAlignment.Center });
            extraRow.Children.Add(NumBox(r.EnergyPerTick, v => { r.EnergyPerTick = (int)v; Validate(false); }, 0, 100_000_000));
            extraRow.Children.Add(new TextBlock { Text = "   ", VerticalAlignment = VerticalAlignment.Center });
            any = true;
        }
        if (schema.HasMana)
        {
            extraRow.Children.Add(new TextBlock { Text = "魔力 mana ", VerticalAlignment = VerticalAlignment.Center });
            extraRow.Children.Add(NumBox(r.Mana, v => { r.Mana = (int)v; Validate(false); }, 0, 100_000_000));
            extraRow.Children.Add(new TextBlock { Text = "   ", VerticalAlignment = VerticalAlignment.Center });
            any = true;
        }
        if (schema.HasBlood)
        {
            extraRow.Children.Add(new TextBlock { Text = "LP blood ", VerticalAlignment = VerticalAlignment.Center });
            extraRow.Children.Add(NumBox(r.Blood, v => { r.Blood = (int)v; Validate(false); }, 0, 100_000_000));
            extraRow.Children.Add(new TextBlock { Text = "   ", VerticalAlignment = VerticalAlignment.Center });
            any = true;
        }
        if (schema.HasTier)
        {
            extraRow.Children.Add(new TextBlock { Text = "祭坛等级 ", VerticalAlignment = VerticalAlignment.Center });
            extraRow.Children.Add(NumBox(r.RitualTier, v => { r.RitualTier = (int)v; Validate(false); }, 1, 20));
            any = true;
        }
        if (any) host.Children.Add(Wrap("数值参数（单位按目标模组解释）", extraRow));

        if (schema.HasHeat)
        {
            var heat = new ComboBox { Width = 180 };
            heat.Items.Add("（不需要加热）");
            heat.Items.Add("heated（加热）");
            heat.Items.Add("superheated（超级加热）");
            heat.SelectedIndex = r.HeatRequirement switch { "heated" => 1, "superheated" => 2, _ => 0 };
            heat.SelectionChanged += (_, _) =>
            {
                if (_building) return;
                r.HeatRequirement = heat.SelectedIndex switch { 1 => "heated", 2 => "superheated", _ => "" };
                Validate(false);
            };
            host.Children.Add(Wrap("加热要求 heatRequirement", heat));
        }

        if (schema.HasFluid)
        {
            host.Children.Add(Wrap("流体（fluid，如 water / lava / #forge:water —— 缺省则该配方无法导出）",
                TextField(r.FluidItem, v => { r.FluidItem = v; Validate(false); })));
            host.Children.Add(Wrap("流体数量（mB，1000 = 1 桶）",
                NumBox(r.FluidAmount, v => { r.FluidAmount = (int)v; Validate(false); }, 1, 1_000_000)));
        }

        if (schema.HasResearch)
            host.Children.Add(Wrap("研究解锁键 research（留空 = 无需研究）",
                TextField(r.Research, v => r.Research = v, validate: true)));

        if (schema.HasTool)
            host.Children.Add(Wrap("工具 / 催化剂标签（如 #forge:tools/knives、#botania:petals）",
                TextField(r.ToolTag, v => r.ToolTag = v, validate: true)));

        if (schema.HasAspects)
        {
            var aspectBox = MultiBox(FormatAspects(r.Aspects), 4);
            aspectBox.TextChanged += (_, _) =>
            {
                if (_building) return;
                r.Aspects = ParseAspects(aspectBox.Text);
                Validate(false);
            };
            host.Children.Add(Wrap("要素需求（每行 要素=数量，如 ignis=8、terra=4）", aspectBox));
        }

        if (r.UnsupportedKeys.Count > 0)
            host.Children.Add(new TextBlock
            {
                Text = "⚠ 导入时发现本模板未建模的字段：" + string.Join(", ", r.UnsupportedKeys) +
                       "\n导出会丢掉它们。要原样保留，请把配方类型改成「自定义/原样导入」。",
                Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x30)),
                FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
            });
    }

    /// <summary>把 schema 实际会写出的字段列出来，让人一眼知道导出的是什么</summary>
    private static IEnumerable<string> DescribeFields(ModRecipeSchema s)
    {
        yield return "type";
        if (s.HasStages) { yield return "stages[]"; yield break; }
        switch (s.Id)
        {
            case "create:pressing":
            case "create:mixing":
            case "create:crushing":
            case "create:cutting":
            case "create:splashing":
            case "create:filling":
            case "create:deploying":
                yield return "ingredients[]"; yield return "results[]"; break;
            case "farmersdelight:cutting":
                yield return "ingredients[]"; yield return "tool"; yield return "result[]"; break;
            case "botania:runic_altar":
                yield return "ingredients[]"; yield return "output"; yield return "mana"; break;
            case "botania:petal_apothecary":
                yield return "ingredients[]"; yield return "output"; yield return "reagent"; break;
            case "thaumcraft:infusion":
            case "thaumcraft:crucible":
                yield return "input"; yield return "ingredients[]"; yield return "aspects{}"; yield return "result"; break;
            case "ars_nouveau:imbuement":
                yield return "input"; yield return "output"; yield return "source"; break;
            case "bloodmagic:altar":
                yield return "input"; yield return "output"; yield return "upgradeLevel"; yield return "blood"; break;
            default:   // Mekanism
                yield return "input{}"; yield return "output{}"; break;
        }
        if (s.HasTime) yield return "processingTime";
        if (s.HasHeat) yield return "heatRequirement";
        if (s.HasFluid) yield return "fluid{item/tag,amount}";
        if (s.HasEnergy) yield return "energy";
        if (s.HasResearch) yield return "research";
        if (s.HasTool && s.Id != "farmersdelight:cutting") yield return "reagent";
    }

    private static string FormatAspects(Dictionary<string, int> aspects) =>
        string.Join("\n", aspects.Select(kv => $"{kv.Key}={kv.Value}"));

    private static Dictionary<string, int> ParseAspects(string text)
    {
        var dict = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split('=', ':', '＝');
            if (parts.Length < 2) continue;
            var key = parts[0].Trim();
            if (key.Length == 0) continue;
            dict[key] = int.TryParse(parts[1].Trim(), out var v) ? Math.Max(0, v) : 0;
        }
        return dict;
    }

    private static string FormatStages(List<RecipeStage> stages)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < stages.Count; i++)
        {
            if (i > 0) sb.Append("\n---\n");
            if (!string.IsNullOrWhiteSpace(stages[i].Note)) sb.Append("# ").Append(stages[i].Note).Append('\n');
            foreach (var input in stages[i].Inputs)
                sb.Append("> ").Append(input.Tag ?? input.Item ?? "").Append(input.Count > 1 ? " x" + input.Count : "").Append('\n');
            foreach (var output in stages[i].Outputs)
                sb.Append("< ").Append(output.Item).Append(output.Count > 1 ? " x" + output.Count : "").Append('\n');
        }
        return sb.ToString().TrimEnd();
    }

    private static List<RecipeStage> ParseStages(string text)
    {
        var list = new List<RecipeStage>();
        RecipeStage? cur = null;
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("---"))
            {
                cur = new RecipeStage();
                list.Add(cur);
                continue;
            }
            if (cur == null) { cur = new RecipeStage(); list.Add(cur); }
            if (line.StartsWith('#')) cur.Note = line[1..].Trim();
            else if (line.StartsWith('>')) { var s = RecipeStack.Parse(line[1..]); if (!s.IsEmpty) cur.Inputs.Add(s); }
            else if (line.StartsWith('<')) { var o = ParseResults(line[1..]).FirstOrDefault(); if (o != null) cur.Outputs.Add(o); }
        }
        return list;
    }

    /// <summary>普通文本框（改动即写回模型）</summary>
    private TextBox TextField(string value, Action<string> set, bool validate = false)
    {
        var b = new TextBox { Text = value ?? "", Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
        b.TextChanged += (_, _) => { if (!_building) set(b.Text.Trim()); };
        if (validate) b.LostFocus += (_, _) => { if (!_building) Validate(false); };
        return b;
    }

    private UIElement Wrap(string label, UIElement content)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        sp.Children.Add(new TextBlock { Text = label, Foreground = (Brush)FindResource("TextDimBrush"), FontSize = 12 });
        sp.Children.Add(content);
        return sp;
    }

    private TextBox NumBox(decimal value, Action<decimal> set, decimal min, decimal max)
    {
        var b = new TextBox { Text = value.ToString(), Width = 80, TextAlignment = TextAlignment.Right };
        b.TextChanged += (_, _) => { if (!_building && decimal.TryParse(b.Text, out var v)) set(Math.Clamp(v, min, max)); };
        return b;
    }

    /// <summary>多行文本编辑器（机器输入/产物、仪式供品/条件、扩展 JSON 共用）</summary>
    private static TextBox MultiBox(string text, int lines, bool wrap = false, bool mono = false)
    {
        var b = new TextBox
        {
            Text = text,
            Width = 460,
            HorizontalAlignment = HorizontalAlignment.Left,
            AcceptsReturn = true,
            MinLines = lines,
            MaxLines = Math.Max(lines, 18),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            FontFamily = mono ? new FontFamily("Consolas, Courier New") : new FontFamily("Segoe UI"),
            FontSize = mono ? 12 : 13
        };
        return b;
    }

    /// <summary>解析多行「物品 x数量」列表（机器输入 / 仪式供品）</summary>
    private static List<RecipeStack> ParseStacks(string text)
    {
        var list = new List<RecipeStack>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var s = RecipeStack.Parse(line);
            if (!s.IsEmpty) list.Add(s);
        }
        return list;
    }

    /// <summary>解析多行「物品 x数量 [概率]」产物列表；概率可写 0.75 或 75%</summary>
    private static List<ResultSpec> ParseResults(string text)
    {
        var list = new List<ResultSpec>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var parts = line.Replace('×', ' ').Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (parts.Count == 0) continue;

            double chance = 1.0;
            int count = 1;
            int last = parts.Count - 1;

            // 从右往左剥：先概率，再数量，剩下的是 ID
            if (last >= 1)
            {
                var tok = parts[last];
                if (tok.EndsWith('%') &&
                    double.TryParse(tok[..^1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var pct))
                {
                    chance = Math.Clamp(pct / 100.0, 0.0001, 1);
                    last--;
                }
                else if (tok.Contains('.') &&
                         double.TryParse(tok, System.Globalization.NumberStyles.Float,
                             System.Globalization.CultureInfo.InvariantCulture, out var pr))
                {
                    chance = Math.Clamp(pr, 0.0001, 1);
                    last--;
                }
            }
            if (last >= 1)
            {
                var tok = parts[last].TrimStart('x', 'X', '×');
                if (int.TryParse(tok, out var c) && c > 0)
                {
                    count = c;
                    last--;
                }
            }
            var id = string.Join(" ", parts.Take(last + 1)).Trim();
            if (id.Length == 0) continue;
            list.Add(new ResultSpec { Item = id, Count = count, Chance = chance });
        }
        return list;
    }

    /// <summary>把产物列表还原成多行文本（用于回填编辑器）</summary>
    private static string FormatResults(IEnumerable<ResultSpec> list) =>
        string.Join("\n", list.Select(o =>
            o.Item + (o.Count == 1 ? "" : " x" + o.Count) + (o.Chance >= 1 ? "" : " " + o.Chance.ToString("0.##",
                System.Globalization.CultureInfo.InvariantCulture))));

    /// <summary>把带数量列表还原成多行文本</summary>
    private static string FormatStacks(IEnumerable<RecipeStack> list) =>
        string.Join("\n", list.Select(o =>
            (o.Tag ?? o.Item ?? "") + (o.Count == 1 ? "" : " x" + o.Count)));

    // ---- 槽位系统 ----
    private readonly Dictionary<(int row, int col), string> _shapedSlots = new();
    private readonly List<string?> _shapelessSlots = new(Enumerable.Repeat<string?>(null, 9));

    private Grid BuildSlotGrid(int rows, int cols, RecipeDefinition r, bool shaped)
    {
        if (shaped)
        {
            _shapedSlots.Clear();
            for (int row = 0; row < 3; row++)
            {
                if (row >= r.Pattern.Count) break;   // 图案行数不足时防御（外部导入数据）
                for (int col = 0; col < 3 && col < r.Pattern[row].Length; col++)
                {
                    char ch = r.Pattern[row][col];
                    if (ch != ' ' && r.Key.TryGetValue(ch.ToString(), out var ing))
                        _shapedSlots[(row, col)] = ing.Display;
                }
            }
        }
        else
        {
            _shapelessSlots.Clear();
            for (int i = 0; i < 9; i++) _shapelessSlots.Add(i < r.ShapelessIngredients.Count ? r.ShapelessIngredients[i].Display : null);
        }

        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        for (int i = 0; i < cols; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        for (int i = 0; i < rows; i++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });

        for (int row = 0; row < rows; row++)
            for (int col = 0; col < cols; col++)
            {
                var slot = MakeSlot();
                string? val = shaped ? _shapedSlots.GetValueOrDefault((row, col)) : _shapelessSlots[row * cols + col];
                SetSlotVisual(slot, val);
                slot.Tag = (row, col, shaped);
                slot.AllowDrop = true;
                slot.Drop += (_, e) =>
                {
                    var s = e.Data.GetData(DataFormats.StringFormat) as string;
                    if (string.IsNullOrWhiteSpace(s)) return;
                    var (rr, cc, isShaped) = ((int, int, bool))slot.Tag!;
                    AssignSlot(rr, cc, isShaped, s, slot, r);
                };
                slot.MouseLeftButtonDown += (_, _) =>
                {
                    // 点击已有内容 → 清除；点击空格且剪贴板有待放置 → 放置
                    var (rr, cc, isShaped) = ((int, int, bool))slot.Tag!;
                    var cur = isShaped ? _shapedSlots.GetValueOrDefault((rr, cc)) : _shapelessSlots[rr * cols + cc];
                    if (!string.IsNullOrEmpty(cur))
                        AssignSlot(rr, cc, isShaped, null, slot, r);
                    else
                    {
                        // 剪贴板可能被其它进程占用，ContainsText/GetText 会抛 COMException
                        try
                        {
                            if (Clipboard.ContainsText())
                                AssignSlot(rr, cc, isShaped, Clipboard.GetText(), slot, r);
                        }
                        catch { /* 剪贴板忙时忽略点击放置 */ }
                    }
                };
                Grid.SetRow(slot, row);
                Grid.SetColumn(slot, col);
                grid.Children.Add(slot);
            }
        return grid;
    }

    private Border MakeSlot()
    {
        return new Border
        {
            Width = 52, Height = 52, Margin = new Thickness(2),
            Background = (Brush)FindResource("SlotDarkBrush"),
            BorderBrush = (Brush)FindResource("SlotBrush"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            Cursor = Cursors.Hand
        };
    }

    private void SetSlotVisual(Border slot, string? val)
    {
        slot.Child = string.IsNullOrEmpty(val) ? null : new TextBlock
        {
            Text = ShortName(val), FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("TextBrush"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        slot.ToolTip = val;
    }

    private static string ShortName(string s) => s.Replace("minecraft:", "");

    private void AssignSlot(int row, int col, bool shaped, string? val, Border slot, RecipeDefinition r)
    {
        val = string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        SetSlotVisual(slot, val);
        if (shaped)
        {
            if (val == null) _shapedSlots.Remove((row, col));
            else _shapedSlots[(row, col)] = val;
            // 重建 pattern/key
            var letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ#";
            var itemToChar = new Dictionary<string, char>();
            r.Key.Clear();
            var pattern = new List<string>();
            for (int rr = 0; rr < 3; rr++)
            {
                var line = new System.Text.StringBuilder();
                for (int cc = 0; cc < 3; cc++)
                {
                    if (!_shapedSlots.TryGetValue((rr, cc), out var item)) { line.Append(' '); continue; }
                    if (!itemToChar.TryGetValue(item, out var ch))
                    {
                        ch = letters[itemToChar.Count % letters.Length];
                        itemToChar[item] = ch;
                        r.Key[ch.ToString()] = IngredientSpec.Parse(item);
                    }
                    line.Append(ch);
                }
                pattern.Add(line.ToString());
            }
            r.Pattern = pattern;
        }
        else
        {
            _shapelessSlots[row * 3 + col] = val;
            r.ShapelessIngredients = _shapelessSlots.Where(v => !string.IsNullOrEmpty(v))
                .Select(v => IngredientSpec.Parse(v!)).ToList();
        }
        Validate(false);
    }

    private UIElement IngRow(string label, RecipeDefinition r, string field)
    {
        var box = new TextBox { Width = 240, Text = field switch
        {
            "Template" => r.Template?.Display ?? "",
            "Base" => r.Base?.Display ?? "",
            "Addition" => r.Addition?.Display ?? "",
            "BrewingBase" => r.BrewingBase?.Display ?? "",
            _ => r.Ingredient?.Display ?? ""
        } };
        box.TextChanged += (_, _) =>
        {
            if (_building) return;
            var ing = string.IsNullOrWhiteSpace(box.Text) ? null : IngredientSpec.Parse(box.Text);
            switch (field)
            {
                case "Template": r.Template = ing; break;
                case "Base": r.Base = ing; break;
                case "Addition": r.Addition = ing; break;
                case "BrewingBase": r.BrewingBase = ing; break;
                default: r.Ingredient = ing ?? new IngredientSpec(); break;
            }
            Validate(false);
        };
        return Wrap(label, box);
    }

    private UIElement BuildPalette()
    {
        string[] items =
        {
            "minecraft:stick", "minecraft:iron_ingot", "minecraft:gold_ingot", "minecraft:copper_ingot",
            "minecraft:diamond", "minecraft:coal", "minecraft:iron_ore", "minecraft:diamond_sword",
            "#minecraft:planks", "#minecraft:logs", "minecraft:glass", "minecraft:string",
            "minecraft:nether_wart", "minecraft:potion", "minecraft:netherite_ingot",
            "minecraft:blaze_rod", "minecraft:ender_pearl", "minecraft:leather",
            // 机器/仪式常用
            "minecraft:redstone", "minecraft:iron_block", "minecraft:gold_block",
            "minecraft:copper_block", "minecraft:lapis_lazuli", "minecraft:quartz",
            "minecraft:amethyst_shard", "minecraft:glowstone_dust", "minecraft:gunpowder",
            "minecraft:slime_ball", "minecraft:obsidian", "minecraft:nether_star",
            "minecraft:experience_bottle", "minecraft:enchanted_book",
            "#minecraft:coals", "#minecraft:stone_tool_materials", "#minecraft:wool",
            // 模组占位（提示用户可换成目标模组 ID）
            "create:andesite_alloy", "create:brass_ingot", "mekanism:enriched_iron",
            "thermal:iron_gear", "botania:mana_petal", "thaumcraft:thaumium_ingot"
        };
        var panel = new WrapPanel();
        foreach (var it in items)
        {
            var b = new Border
            {
                Width = 92, Margin = new Thickness(3), Padding = new Thickness(6, 4, 6, 4),
                Background = (Brush)FindResource("Panel2Brush"),
                BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand, Tag = it
            };
            b.Child = new TextBlock { Text = ShortName(it), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            b.MouseLeftButtonDown += (sender, e) =>
            {
                try { Clipboard.SetText((string)((Border)sender).Tag); } catch { }
                DragDrop.DoDragDrop(b, new DataObject(DataFormats.StringFormat, (string)b.Tag), DragDropEffects.Copy);
            };
            panel.Children.Add(b);
        }
        return panel;
    }

    // ============ 验证 ============
    private void Validate(bool popup)
    {
        var items = new List<ValidationItemVm>();
        if (_current != null)
        {
            foreach (var issue in RecipeValidator.Validate(_current))
                items.Add(new ValidationItemVm
                {
                    Badge = issue.Severity switch { IssueSeverity.Error => "✖错误", IssueSeverity.Warning => "⚠警告", _ => "ⓘ提示" },
                    Message = issue.Message, Suggestion = issue.Suggestion
                });
        }
        ValidationList.ItemsSource = items;
        if (popup && items.Count == 0)
            MessageBox.Show("当前配方验证通过，没有发现问题。", "验证结果", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Validate_Click(object sender, RoutedEventArgs e) => Validate(true);

    private void ValidateAll_Click(object sender, RoutedEventArgs e)
    {
        int bad = 0, warn = 0;
        foreach (var it in _all)
        {
            var issues = RecipeValidator.Validate(it.Recipe);
            bad += issues.Count(i => i.Severity == IssueSeverity.Error);
            warn += issues.Count(i => i.Severity == IssueSeverity.Warning);
        }
        MessageBox.Show($"全部 {_all.Count} 个配方验证完成：\n错误 {bad} 个，警告 {warn} 个。", "批量验证",
            MessageBoxButton.OK, bad > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    // ============ JSON 导入 / 导出 ============
    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) { MessageBox.Show("请先选择配方。"); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog
        { Filter = "JSON 配方 (*.json)|*.json", FileName = _current.Id.Split(':').LastOrDefault() + ".json" };
        if (dlg.ShowDialog() != true) return;
        var text = RecipeJsonSerializer.ToDatapackJson(_current);
        if (text == null)
        {
            MessageBox.Show(
                "这个配方没有命中任何模组配方模板，无法生成目标模组认识的 JSON。\n\n" +
                "请在编辑区的「配方模板」下拉里选一个与目标模组一致的模板；" +
                "如果该模组尚未内置，请把配方类型改为「自定义/原样导入」并填入完整 JSON。",
                "无法导出", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            SafeFile.WriteAllText(dlg.FileName, text, backup: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show("导出失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        AppContext.SetStatus($"配方已导出：{dlg.FileName}");
    }

    private void ImportJson_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "JSON 配方 (*.json)|*.json|全部文件 (*.*)|*.*", Multiselect = true };
        if (dlg.ShowDialog() != true) return;
        int ok = 0, failed = 0;
        foreach (var file in dlg.FileNames)
        {
            try
            {
                var r = RecipeJsonSerializer.FromJson(Path.GetFileNameWithoutExtension(file), File.ReadAllText(file));
                if (r == null) { failed++; continue; }
                r.Category = "导入";
                _all.Add(new RecipeListItem { Recipe = r });
                ok++;
            }
            catch { failed++; }   // 单个文件损坏不影响其余导入
        }
        ApplyFilter();
        MessageBox.Show(failed > 0
            ? $"成功导入 {ok} 个配方，{failed} 个文件解析失败（JSON 格式损坏或不受支持）。"
            : $"成功导入 {ok} 个配方。", "导入完成",
            MessageBoxButton.OK, failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private void ExportPack_Click(object sender, RoutedEventArgs e)
    {
        var p = AppContext.CurrentProject;
        if (p == null || _all.Count == 0) { MessageBox.Show("请先打开项目并确保有配方。"); return; }
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择数据包输出目录" };
        if (dlg.ShowDialog() != true) return;
        var ver = Core.Models.McVersions.Find(p.McVersion);
        var files = RecipeJsonSerializer.ExportToDatapack(_all.Select(i => i.Recipe), dlg.FolderName,
            p.ModId.ToLowerInvariant(), ver?.DataPackFormat ?? 15, out var skipped);
        var note = skipped.Count == 0
            ? $"已导出 {files.Count} 个文件到：\n{dlg.FolderName}\n\n该目录即为完整数据包，可直接放入存档 datapacks 使用。"
            : $"已导出 {files.Count} 个文件到：\n{dlg.FolderName}\n\n有 {skipped.Count} 个配方因未选择模组模板而被跳过：\n" +
              string.Join("\n", skipped.Take(10)) + (skipped.Count > 10 ? "\n…" : "");
        MessageBox.Show(note, "数据包导出", MessageBoxButton.OK,
            skipped.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void SaveAll_Click(object sender, RoutedEventArgs e)
    {
        var p = AppContext.CurrentProject;
        if (p == null) { MessageBox.Show("请先打开项目。"); return; }
        var dir = AppContext.DirRecipes(p);
        var invalidChars = Path.GetInvalidFileNameChars();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int saved = 0, failed = 0;
        foreach (var it in _all)
        {
            var raw = it.Recipe.Id.Contains(':') ? it.Recipe.Id.Split(':', 2)[1] : it.Recipe.Id;
            // 文件名净化：替换非法字符，避免保存时抛异常
            var path = new string(raw.Select(c => invalidChars.Contains(c) ? '_' : c).ToArray()).Trim();
            if (string.IsNullOrWhiteSpace(path)) { failed++; continue; }
            // 同一次保存中重名配方自动编号，避免后者静默覆盖前者
            var basePath = path;
            int n = 2;
            while (!used.Add(path)) path = $"{basePath}_{n++}";
            try
            {
                var recipeText = RecipeJsonSerializer.ToDatapackJson(it.Recipe);
                if (recipeText == null) { failed++; continue; }   // 未选模板的模组配方不落盘，避免存下假配方
                var wrapper = new JsonObject
                {
                    ["app"] = new JsonObject { ["category"] = it.Recipe.Category, ["description"] = it.Recipe.Description },
                    ["recipe"] = JsonNode.Parse(recipeText)
                };
                SafeFile.WriteAllText(Path.Combine(dir, path + ".json"), wrapper.ToJsonString(new() { WriteIndented = true }), backup: false);
                saved++;
            }
            catch { failed++; }
        }
        var summary = $"已保存 {saved} / {_all.Count} 个配方到 {dir}" + (failed > 0 ? $"（{failed} 个失败）" : "");
        AppContext.SetStatus(summary);
        MessageBox.Show(failed > 0 ? summary : $"已保存 {saved} 个配方到项目配方库。",
            failed > 0 ? "保存完成（部分失败）" : "保存完成", MessageBoxButton.OK,
            failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }
}

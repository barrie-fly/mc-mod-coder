using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MCModCoder.Core;

namespace MCModCoder.Modules;

/// <summary>
/// 轻量颜色选择器：RGB 滑块 + 十六进制输入 + 预设色板。
/// WPF 没有内置 ColorPicker，避免为此引入大型第三方控件库。
/// </summary>
public sealed class ColorPickerDialog : Window
{
    private readonly Slider _r, _g, _b;
    private readonly TextBox _hex;
    private readonly Border _preview;
    private bool _syncing;

    public string SelectedHex { get; private set; } = "#FFFFFF";

    public ColorPickerDialog(string? initial)
    {
        if (!ColorUtil.TryParseHex(initial, out var rgb)) rgb = (255, 255, 255);

        Title = "选择颜色";
        Width = 352;
        Height = 470;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = TryFindResource("PanelBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x22, 0x24, 0x28));
        Foreground = TryFindResource("TextBrush") as Brush ?? Brushes.White;
        FontSize = 12.5;

        var root = new StackPanel { Margin = new Thickness(14) };

        _preview = new Border
        {
            Height = 64,
            CornerRadius = new CornerRadius(6),
            BorderBrush = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(_preview);

        var hexRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        hexRow.Children.Add(new TextBlock
        {
            Text = "十六进制", VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Foreground = TryFindResource("TextDimBrush") as Brush ?? Brushes.LightGray
        });
        _hex = new TextBox { Width = 96, Text = ColorUtil.ToHex(rgb.R, rgb.G, rgb.B) };
        DockPanel.SetDock(_hex, Dock.Right);
        hexRow.Children.Add(_hex);
        root.Children.Add(hexRow);

        _r = AddChannel(root, "R", rgb.R, out _);
        _g = AddChannel(root, "G", rgb.G, out _);
        _b = AddChannel(root, "B", rgb.B, out _);

        // 预设色板
        root.Children.Add(new TextBlock
        {
            Text = "预设", Margin = new Thickness(0, 8, 0, 4),
            Foreground = TryFindResource("TextDimBrush") as Brush ?? Brushes.LightGray
        });
        var presets = new WrapPanel();
        string[] colors =
        {
            "#FFE066", "#FF5722", "#FF3B30", "#FF9500", "#FFCC00", "#34C759",
            "#00C7BE", "#30B0C7", "#007AFF", "#5856D6", "#AF52DE", "#FF2D55",
            "#A2845E", "#8E8E93", "#FFFFFF", "#C7C7CC", "#000000", "#4C8DFF"
        };
        foreach (var hex in colors)
        {
            ColorUtil.TryParseHex(hex, out var c);
            var swatch = new Button
            {
                Width = 30, Height = 24, Margin = new Thickness(3),
                Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)),
                BorderBrush = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray,
                BorderThickness = new Thickness(1),
                ToolTip = hex,
                Tag = hex
            };
            swatch.Click += (_, _) =>
            {
                if (ColorUtil.TryParseHex((string)swatch.Tag, out var picked))
                    SetColor(picked.R, picked.G, picked.B);
            };
            presets.Children.Add(swatch);
        }
        root.Children.Add(presets);

        // 底部按钮
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var cancel = new Button { Content = "取消", Width = 80, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        var ok = new Button { Content = "确定", Width = 80, Height = 28, IsDefault = true };
        ok.Click += (_, _) =>
        {
            if (!ColorUtil.TryParseHex(_hex.Text, out var c))
            {
                MessageBox.Show(this, "颜色格式无效，请使用 #RRGGBB。", "颜色", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SelectedHex = ColorUtil.ToHex(c.R, c.G, c.B);
            DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);

        Content = root;

        _r.ValueChanged += (_, _) => SliderChanged();
        _g.ValueChanged += (_, _) => SliderChanged();
        _b.ValueChanged += (_, _) => SliderChanged();
        _hex.TextChanged += (_, _) =>
        {
            if (_syncing) return;
            if (ColorUtil.TryParseHex(_hex.Text, out var c))
                SetColor(c.R, c.G, c.B, updateHex: false);
        };
        SetColor(rgb.R, rgb.G, rgb.B);
    }

    private Slider AddChannel(StackPanel root, string name, byte value, out TextBlock valueText)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        row.Children.Add(new TextBlock
        {
            Text = name, Width = 18, VerticalAlignment = VerticalAlignment.Center,
            Foreground = TryFindResource("TextDimBrush") as Brush ?? Brushes.LightGray
        });
        valueText = new TextBlock
        {
            Text = value.ToString(), Width = 34, TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = TryFindResource("TextDimBrush") as Brush ?? Brushes.LightGray
        };
        DockPanel.SetDock(valueText, Dock.Right);
        row.Children.Add(valueText);

        var slider = new Slider { Minimum = 0, Maximum = 255, Value = value, TickFrequency = 1 };
        row.Children.Add(slider);
        root.Children.Add(row);
        return slider;
    }

    private void SliderChanged()
    {
        if (_syncing) return;
        SetColor((byte)_r.Value, (byte)_g.Value, (byte)_b.Value);
    }

    private void SetColor(byte r, byte g, byte b, bool updateHex = true)
    {
        _syncing = true;
        try
        {
            if (updateHex) _hex.Text = ColorUtil.ToHex(r, g, b);
            _r.Value = r; _g.Value = g; _b.Value = b;
            _preview.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            SelectedHex = ColorUtil.ToHex(r, g, b);
        }
        finally
        {
            _syncing = false;
        }
    }
}

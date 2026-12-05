using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using MCModCoder.Core.Models;
using MCModCoder.Core.Serialization;
using MCModCoder.Core.Services;
using Microsoft.Win32;

namespace MCModCoder.Modules;

public partial class StructureEditorView : UserControl
{
    private readonly StructureData _struct = new() { Name = "NewStructure", SizeX = 16, SizeY = 16, SizeZ = 16 };
    private StructureData? _clipboard;
    private CameraRig? _rig;
    private string _preset = "overview";
    private bool _syncingPreset;
    private Point _lastPos;
    private bool _orbiting, _painting, _panning;
    private bool _paintErase;
    private GeometryModel3D? _groundModel;
    private GeometryModel3D? _axisXModel, _axisYModel, _axisZModel, _boundaryModel;
    private readonly List<string> _blockIds = new();
    private int _selectedPaletteIndex = 1;
    private string _selectedBlockId = "minecraft:stone";
    private bool _syncingPalette;
    private bool _batching;
    private (int x, int y, int z) _batchStart;
    private (int x, int y, int z) _batchNormal;
    private bool _batchErase;

    public StructureEditorView()
    {
        InitializeComponent();
        BuildBlockFilter();
        BuildDefaultScene();
        RefreshBlockList();
        UpdateInfo();
        // 只在可见期间订阅静态推送事件：不可见时不接收（推送会暂存在 AppContext.PendingStructure），
        // 重新进入时再取用；同时避免视图被多次创建时重复订阅造成一次推送多次套用。
        Loaded += (_, _) =>
        {
            _rig?.Attach();
            AppContext.StructurePushed += OnStructurePushed;
            if (AppContext.TakePendingStructure() is { } pending)
            {
                CopyInto(pending);
                AppContext.SetStatus($"已接收结构「{pending.Name}」（来自地牢编辑器）。");
            }
        };
        Unloaded += (_, _) =>
        {
            _rig?.Detach();
            AppContext.StructurePushed -= OnStructurePushed;
        };
    }

    private void OnStructurePushed(StructureData s)
    {
        AppContext.TakePendingStructure();   // 已实时应用，清掉中转副本避免下次进入重复套用
        CopyInto(s);
        AppContext.SetStatus($"已接收结构「{s.Name}」（来自地牢编辑器）。");
    }

    private void CopyInto(StructureData s)
    {
        _struct.Name = s.Name; _struct.Palette = new List<string>(s.Palette);
        _struct.Blocks = new Dictionary<string, int>(s.Blocks);
        _struct.SizeX = s.SizeX; _struct.SizeY = s.SizeY; _struct.SizeZ = s.SizeZ;
        SizeXBox.Text = s.SizeX.ToString(); SizeYBox.Text = s.SizeY.ToString(); SizeZBox.Text = s.SizeZ.ToString();
        _selectedBlockId = _struct.Palette.Count > 1 ? _struct.Palette[1] : "minecraft:stone";
        _selectedPaletteIndex = EnsurePaletteIndex(_selectedBlockId);
        RefreshBlockList();
        UpdateSceneForSize();
        RebuildBlocks(); UpdateInfo();
        // 结构尺寸/内容变化 → 平滑重新取景（保持当前角度）
        _rig?.AnimateTo(_rig.Theta, _rig.Phi, FitDistance(), StructCenter(), 600);
    }

    // ================= 场景 =================
    private void BuildDefaultScene()
    {
        var scene = new Model3DGroup();

        // 灯光
        scene.Children.Add(new AmbientLight(Color.FromRgb(0x60, 0x64, 0x6C)));
        var sun = new DirectionalLight(Color.FromRgb(0xFF, 0xF2, 0xD9), new Vector3D(-0.6, -1, -0.4));
        scene.Children.Add(sun);

        // 地面（棋盘格）：必须与结构包围盒同心，边长按 X/Z 较大者留出余量。
        // 旧实现用 SizeX*2 且平移 SizeX，平面覆盖 0..2*SizeX，与 0..SizeX 的结构错位。
        double groundSpan = Math.Max(_struct.SizeX, _struct.SizeZ) * 1.6 + 4;
        var ground = new GeometryModel3D(MakePlaneMesh(groundSpan), MakeCheckerMaterial())
        { Transform = new TranslateTransform3D(_struct.SizeX / 2.0, -0.02, _struct.SizeZ / 2.0) };
        _groundModel = ground;
        scene.Children.Add(ground);

        // 坐标轴（X 红 / Z 绿 / Y 蓝；与 Minecraft 右手系一致）
        _axisXModel = MakeAxis(new Point3D(0, 0, 0), new Point3D(_struct.SizeX + 2, 0, 0), Colors.IndianRed);
        _axisYModel = MakeAxis(new Point3D(0, 0, 0), new Point3D(0, _struct.SizeY + 2, 0), Colors.CornflowerBlue);
        _axisZModel = MakeAxis(new Point3D(0, 0, 0), new Point3D(0, 0, _struct.SizeZ + 2), Colors.LightGreen);
        scene.Children.Add(_axisXModel);
        scene.Children.Add(_axisYModel);
        scene.Children.Add(_axisZModel);

        // 相机装置（含预设动画与自由视角）
        InitCamera();
        Viewport.Children.Add(new ModelVisual3D { Content = scene });
        var blocksRoot = new ModelVisual3D();
        Viewport.Children.Add(blocksRoot);

        // 半透明边界框
        _boundaryModel = AddBoundaryBox(scene);
        RebuildBlocks();
    }

    private static MeshGeometry3D MakePlaneMesh(double size)
    {
        var m = new MeshGeometry3D();
        double half = size / 2;
        m.Positions = new Point3DCollection
        {
            new(-half,0,-half), new(half,0,-half), new(half,0,half), new(-half,0,half)
        };
        m.TriangleIndices = new Int32Collection { 0, 2, 1, 0, 3, 2 };
        m.TextureCoordinates = new PointCollection { new(0,0), new(1,0), new(1,1), new(0,1) };
        m.Normals = new Vector3DCollection { new(0,1,0), new(0,1,0), new(0,1,0), new(0,1,0) };
        return m;
    }

    private static Material MakeCheckerMaterial()
    {
        int n = 64;
        var bmp = new System.Windows.Media.Imaging.WriteableBitmap(n, n, 96, 96, PixelFormats.Bgr24, null);
        int stride = n * 3;
        var px = new byte[stride * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                bool dark = (x / 8 + y / 8) % 2 == 0;
                int i = y * stride + x * 3;
                px[i] = dark ? (byte)0x3C : (byte)0x2A;
                px[i + 1] = dark ? (byte)0x40 : (byte)0x2D;
                px[i + 2] = dark ? (byte)0x46 : (byte)0x31;
            }
        bmp.WritePixels(new Int32Rect(0, 0, n, n), px, stride, 0);
        return new DiffuseMaterial(new ImageBrush(bmp) { ViewportUnits = BrushMappingMode.Absolute, TileMode = TileMode.FlipY });
    }

    private static GeometryModel3D MakeAxis(Point3D a, Point3D b, Color color)
        => new(MakeAxisMesh(a, b), new DiffuseMaterial(new SolidColorBrush(color)));

    private static MeshGeometry3D MakeAxisMesh(Point3D a, Point3D b)
    {
        var mesh = new MeshGeometry3D();
        var dir = b - a;
        if (dir.LengthSquared < 0.0001) dir = new Vector3D(0, 1, 0);
        dir.Normalize();
        var perp = Vector3D.CrossProduct(dir, new Vector3D(0, 1, 0));
        if (perp.LengthSquared < 0.01) perp = new Vector3D(1, 0, 0);
        perp.Normalize();
        double w = 0.04;
        var p1 = a + perp * w; var p2 = a - perp * w;
        var p3 = b - perp * w; var p4 = b + perp * w;
        mesh.Positions = new Point3DCollection { p1, p2, p3, p4 };
        mesh.TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 };
        return mesh;
    }

    /// <summary>结构尺寸变化后同步地面、边界框与三根坐标轴，避免"地面/轴还停在旧尺寸"。</summary>
    private void UpdateSceneForSize()
    {
        if (_groundModel != null)
        {
            double span = Math.Max(_struct.SizeX, _struct.SizeZ) * 1.6 + 4;
            _groundModel.Geometry = MakePlaneMesh(span);
            _groundModel.Transform = new TranslateTransform3D(_struct.SizeX / 2.0, -0.02, _struct.SizeZ / 2.0);
        }
        if (_boundaryModel != null)
        {
            _boundaryModel.Geometry = BoxMesh(_struct.SizeX, 0.05, _struct.SizeZ);
            _boundaryModel.Transform = new TranslateTransform3D(_struct.SizeX / 2.0, -0.05, _struct.SizeZ / 2.0);
        }
        if (_axisXModel != null) _axisXModel.Geometry = MakeAxisMesh(new Point3D(0, 0, 0), new Point3D(_struct.SizeX + 2, 0, 0));
        if (_axisYModel != null) _axisYModel.Geometry = MakeAxisMesh(new Point3D(0, 0, 0), new Point3D(0, _struct.SizeY + 2, 0));
        if (_axisZModel != null) _axisZModel.Geometry = MakeAxisMesh(new Point3D(0, 0, 0), new Point3D(0, 0, _struct.SizeZ + 2));
    }

    private GeometryModel3D AddBoundaryBox(Model3DGroup scene)
    {
        var c = new Color { A = 40, R = 0x4C, G = 0x8D, B = 0xFF };
        var mat = new DiffuseMaterial(new SolidColorBrush(c));
        double sx = _struct.SizeX, sz = _struct.SizeZ;
        var model = new GeometryModel3D(BoxMesh(sx, 0.05, sz), mat)
        { Transform = new TranslateTransform3D(sx / 2, -0.05, sz / 2) };
        scene.Children.Add(model);
        return model;
    }

    // ---- 方块网格 ----
    private static MeshGeometry3D BoxMesh(double sx, double sy, double sz)
    {
        double hx = sx / 2, hy = sy / 2, hz = sz / 2;
        var m = new MeshGeometry3D();
        var P = new Point3DCollection();
        var N = new Vector3DCollection();
        var I = new Int32Collection();
        void Face(Vector3D n, Point3D a, Point3D b, Point3D c, Point3D d)
        {
            int s = P.Count;
            P.Add(a); P.Add(b); P.Add(c); P.Add(d);
            N.Add(n); N.Add(n); N.Add(n); N.Add(n);
            I.Add(s); I.Add(s + 1); I.Add(s + 2); I.Add(s); I.Add(s + 2); I.Add(s + 3);
        }
        Face(new(0, 1, 0),  new(-hx,hy,-hz), new(-hx,hy,hz), new(hx,hy,hz), new(hx,hy,-hz));
        Face(new(0,-1,0),  new(-hx,-hy,-hz), new(hx,-hy,-hz), new(hx,-hy,hz), new(-hx,-hy,hz));
        Face(new(0,0,1),   new(-hx,-hy,hz), new(hx,-hy,hz), new(hx,hy,hz), new(-hx,hy,hz));
        Face(new(0,0,-1),  new(-hx,-hy,-hz), new(-hx,hy,-hz), new(hx,hy,-hz), new(hx,-hy,-hz));
        Face(new(1,0,0),   new(hx,-hy,-hz), new(hx,hy,-hz), new(hx,hy,hz), new(hx,-hy,hz));
        Face(new(-1,0,0),  new(-hx,-hy,-hz), new(-hx,-hy,hz), new(-hx,hy,hz), new(-hx,hy,-hz));
        m.Positions = P; m.Normals = N; m.TriangleIndices = I;
        return m;
    }

    private static Color BlockColor(string blockId)
    {
        uint h = 2166136261;
        foreach (var c in blockId) { h ^= c; h *= 16777619; }
        byte r = (byte)((h >> 16) & 0x7F), g = (byte)((h >> 8) & 0x7F), b = (byte)(h & 0x7F);
        return Color.FromRgb((byte)(r + 0x55), (byte)(g + 0x55), (byte)(b + 0x55));
    }

    private void RebuildBlocks()
    {
        var root = Viewport.Children.OfType<ModelVisual3D>().ElementAtOrDefault(1);
        if (root == null) return;
        var group = new Model3DGroup();
        foreach (var (key, idx) in _struct.Blocks)
        {
            if (idx <= 0 || idx >= _struct.Palette.Count) continue;
            if (!TryParseKey(key, out int x, out int y, out int z)) continue;   // 跳过损坏数据，不中断渲染
            var color = BlockColor(_struct.Palette[idx]);
            var mesh = BoxMesh(1, 1, 1);
            var model = new GeometryModel3D(mesh, new DiffuseMaterial(new SolidColorBrush(color)))
            {
                Transform = new TranslateTransform3D(x + 0.5, y + 0.5, z + 0.5)
            };
            group.Children.Add(model);
        }
        root.Content = group;
    }

    // ================= 相机 =================
    private Point3D StructCenter() => new(_struct.SizeX / 2.0, _struct.SizeY / 2.0, _struct.SizeZ / 2.0);

    /// <summary>按结构尺寸计算合适的观察距离</summary>
    private double FitDistance() =>
        Math.Clamp(Math.Max(_struct.SizeX, Math.Max(_struct.SizeY, _struct.SizeZ)) * 1.7 + 6,
            10, CameraRig.MaxDistance);

    private void InitCamera()
    {
        _rig = new CameraRig(Viewport, StructCenter());
        _rig.JumpTo(Math.PI / 4, Math.PI / 4.4, FitDistance(), StructCenter());
        // 用户手动旋转/平移/缩放 → 自动切到"自由"视角单选
        _rig.UserInteracted += () =>
        {
            if (_preset == "free" || _syncingPreset) return;
            _syncingPreset = true;
            PresetFree.IsChecked = true;
            _syncingPreset = false;
            _preset = "free";
        };
    }

    private void GotoOverview() => _rig!.AnimateTo(Math.PI / 4, Math.PI / 4.4, FitDistance(), StructCenter());

    /// <summary>视角预设切换（全景/俯视/侧视/正视/自由）——统一缓动动画过渡，避免生硬跳变</summary>
    private void Preset_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingPreset || _rig == null) return;   // XAML 初始化期间事件先于相机装置就绪
        if (sender is not RadioButton rb) return;
        _preset = rb.Tag as string ?? "overview";
        switch (_preset)
        {
            case "free":
                return;   // 自由模式：相机保持现状，交由用户操控
            case "overview":
                GotoOverview();
                break;
            case "top":     // 俯视：自上而下，方位角不变以保持画面稳定
                _rig.AnimateTo(_rig.Theta, 0.10, FitDistance(), StructCenter());
                break;
            case "side":    // 侧视：自 +X 方向
                _rig.AnimateTo(Math.PI / 2, 0.30, FitDistance(), StructCenter());
                break;
            case "front":   // 正视：自 +Z 方向
                _rig.AnimateTo(0, 0.30, FitDistance(), StructCenter());
                break;
        }
        AppContext.SetStatus($"视角：{rb.Content}（平滑过渡）。");
    }

    private void ResetView_Click(object sender, RoutedEventArgs e)
    {
        if (_rig == null) return;
        if (PresetOverview.IsChecked == true)
        {
            _preset = "overview";
            GotoOverview();
        }
        else
        {
            PresetOverview.IsChecked = true;   // 触发 Preset_Changed 完成动画
        }
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        _rig?.Zoom(e.Delta / 60.0);
    }

    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _lastPos = e.GetPosition(Viewport);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        Focus();   // 让 Ctrl+C/V/D 快捷键能收到键盘事件

        // Shift+左键拖拽 = 矩形批量填充；Shift+右键拖拽 = 矩形批量擦除
        if (shift && (e.ChangedButton == MouseButton.Left || e.ChangedButton == MouseButton.Right))
        {
            var face = HitTestFace(_lastPos);
            if (face != null)
            {
                _batching = true;
                _batchErase = e.ChangedButton == MouseButton.Right;
                _batchStart = _batchErase ? face.Value.hit : face.Value.place;
                _batchNormal = face.Value.normal;
                Viewport.CaptureMouse();
                AppContext.SetStatus("批量填充：拖到对角线位置后松开鼠标。");
                return;
            }
        }

        if (e.ChangedButton == MouseButton.Middle ||
            (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)))
        {
            if (shift) _panning = true;   // Shift+中键 平移
            else _orbiting = true;
            Viewport.CaptureMouse();
            return;
        }
        if (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            _panning = true;              // Alt+左键 平移
            Viewport.CaptureMouse();
            return;
        }
        if (e.ChangedButton == MouseButton.Left || e.ChangedButton == MouseButton.Right)
        {
            _painting = true;
            _paintErase = e.ChangedButton == MouseButton.Right;
            HandlePaint(e);
        }
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(Viewport);
        if (_orbiting)
        {
            _rig?.Orbit(-(pos.X - _lastPos.X) * 0.01, (pos.Y - _lastPos.Y) * 0.01);
            _lastPos = pos;
            return;
        }
        if (_panning)
        {
            _rig?.Pan(pos.X - _lastPos.X, pos.Y - _lastPos.Y);
            _lastPos = pos;
            return;
        }
        if (_batching)
        {
            _lastPos = pos;
            return;   // 松开鼠标时一次性填充，避免拖动过程中反复重建模型
        }
        if (_painting && e.LeftButton == MouseButtonState.Pressed)
        {
            HandlePaint(e);
        }
        _lastPos = pos;
    }

    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_batching)
        {
            var face = HitTestFace(e.GetPosition(Viewport));
            if (face != null) FillBatch(face.Value);
            _batching = false;
            Viewport.ReleaseMouseCapture();
            return;
        }
        _orbiting = false; _painting = false; _panning = false;
        Viewport.ReleaseMouseCapture();
    }

    /// <summary>在命中面所在平面上，按起点/终点围出的矩形批量填充或擦除。</summary>
    private void FillBatch(((int x, int y, int z) hit, (int x, int y, int z) place, (int x, int y, int z) normal) face)
    {
        var end = _batchErase ? face.hit : face.place;
        var (sx, sy, sz) = _batchStart;
        var (nx, ny, nz) = _batchNormal;

        int x0, x1, y0, y1, z0, z1;
        if (ny != 0)
        {
            y0 = y1 = sy;
            x0 = Math.Min(sx, end.x); x1 = Math.Max(sx, end.x);
            z0 = Math.Min(sz, end.z); z1 = Math.Max(sz, end.z);
        }
        else if (nx != 0)
        {
            x0 = x1 = sx;
            y0 = Math.Min(sy, end.y); y1 = Math.Max(sy, end.y);
            z0 = Math.Min(sz, end.z); z1 = Math.Max(sz, end.z);
        }
        else
        {
            z0 = z1 = sz;
            x0 = Math.Min(sx, end.x); x1 = Math.Max(sx, end.x);
            y0 = Math.Min(sy, end.y); y1 = Math.Max(sy, end.y);
        }

        x0 = Math.Max(0, x0); x1 = Math.Min(_struct.SizeX - 1, x1);
        y0 = Math.Max(0, y0); y1 = Math.Min(_struct.SizeY - 1, y1);
        z0 = Math.Max(0, z0); z1 = Math.Min(_struct.SizeZ - 1, z1);
        if (x0 > x1 || y0 > y1 || z0 > z1) return;

        long volume = (long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1);
        if (volume > 8192)
        {
            AppContext.SetStatus($"批量区域过大（{volume} 格），已取消；请缩小拖拽范围。");
            return;
        }

        int idx = _batchErase ? 0 : _selectedPaletteIndex;
        if (!_batchErase && idx <= 0) return;
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                for (int z = z0; z <= z1; z++)
                    _struct.Set(x, y, z, idx);

        RebuildBlocks(); UpdateInfo();
        AppContext.SetStatus(_batchErase
            ? $"已批量擦除 {volume} 格。"
            : $"已批量填充 {volume} 格（{_selectedBlockId}）。");
    }

    // ================= 放置 / 删除 =================
    private void HandlePaint(MouseEventArgs e)
    {
        var hit = HitTestCell(e.GetPosition(Viewport));
        if (hit == null) return;
        var (cell, place) = hit.Value;
        var (x, y, z) = cell;
        if (x < 0 || y < 0 || z < 0 || x >= _struct.SizeX || y >= _struct.SizeY || z >= _struct.SizeZ) return;
        if (_paintErase)
        {
            if (_struct.Get(x, y, z) != 0) { _struct.Set(x, y, z, 0); RebuildBlocks(); UpdateInfo(); }
        }
        else
        {
            int idx = _selectedPaletteIndex;
            if (idx <= 0) return;
            if (_struct.Get(x, y, z) != idx) { _struct.Set(x, y, z, idx); RebuildBlocks(); UpdateInfo(); }
        }
    }

    /// <summary>
    /// 命中测试：返回被命中的方块格、放置格与命中面法线。
    /// 地面用模型引用判断（旧实现用顶点数量猜，网格一变就会误判）。
    /// </summary>
    private ((int x, int y, int z) hit, (int x, int y, int z) place, (int x, int y, int z) normal)?
        HitTestFace(Point pos)
    {
        var result = VisualTreeHelper.HitTest(Viewport, pos) as RayHitTestResult;
        if (result is not RayMeshGeometry3DHitTestResult meshHit) return null;

        var model = meshHit.ModelHit as GeometryModel3D;
        if (model == null) return null;

        if (ReferenceEquals(model, _groundModel))
        {
            var p = result.PointHit;
            int gx = (int)Math.Floor(p.X), gz = (int)Math.Floor(p.Z);
            var cell = (gx, 0, gz);
            return (cell, cell, (0, 1, 0));
        }

        if (model.Transform is not TranslateTransform3D t) return null;
        int cx = (int)Math.Round(t.OffsetX - 0.5);
        int cy = (int)Math.Round(t.OffsetY - 0.5);
        int cz = (int)Math.Round(t.OffsetZ - 0.5);

        // 放置/删除都从命中格出发；法线取命中点相对方块中心偏移最大的轴
        var d = result.PointHit - new Point3D(cx + 0.5, cy + 0.5, cz + 0.5);
        var normal = Math.Abs(d.X) > Math.Abs(d.Y) && Math.Abs(d.X) > Math.Abs(d.Z) ? (Math.Sign(d.X), 0, 0)
                   : Math.Abs(d.Y) > Math.Abs(d.Z) ? (0, Math.Sign(d.Y), 0)
                   : (0, 0, Math.Sign(d.Z));
        var hit = (cx, cy, cz);
        var place = (cx + normal.Item1, cy + normal.Item2, cz + normal.Item3);
        return (hit, place, normal);
    }

    private ((int x, int y, int z), bool place)? HitTestCell(Point pos)
    {
        var face = HitTestFace(pos);
        if (face == null) return null;
        return _paintErase ? (face.Value.hit, false) : (face.Value.place, true);
    }

    // ================= 调色板 =================
    private void BuildBlockFilter()
    {
        BlockCategory.Items.Add("全部");
        foreach (var g in BlockCatalog.Categories) BlockCategory.Items.Add(g.Name);
        BlockCategory.SelectedIndex = 0;
    }

    /// <summary>按分类 + 关键字重建方块列表；已用调色板中的方块始终保留，避免导入结构后丢失选项。</summary>
    private void RefreshBlockList(string? selectId = null)
    {
        _syncingPalette = true;
        try
        {
            _blockIds.Clear();
            PaletteCombo.Items.Clear();
            var cat = BlockCategory.SelectedItem as string ?? "全部";
            IEnumerable<string> source = cat == "全部"
                ? BlockCatalog.All
                : BlockCatalog.Categories.FirstOrDefault(g => g.Name == cat)?.Blocks ?? Array.Empty<string>();
            source = source.Concat(_struct.Palette.Skip(1)).Distinct(StringComparer.Ordinal);

            var kw = BlockSearch.Text?.Trim() ?? "";
            foreach (var id in source)
            {
                if (kw.Length > 0 && !id.Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;
                _blockIds.Add(id);
                PaletteCombo.Items.Add(Short(id));
            }

            var target = selectId ?? _selectedBlockId;
            int idx = _blockIds.FindIndex(id => string.Equals(id, target, StringComparison.Ordinal));
            if (idx < 0 && _blockIds.Count > 0) idx = 0;
            if (idx >= 0)
            {
                PaletteCombo.SelectedIndex = idx;
                _selectedBlockId = _blockIds[idx];
                _selectedPaletteIndex = EnsurePaletteIndex(_selectedBlockId);
            }
        }
        finally
        {
            _syncingPalette = false;
        }
    }

    private void BlockCategory_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshBlockList();
    }

    private void BlockSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshBlockList();
    }

    private void PaletteCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPalette || PaletteCombo.SelectedIndex < 0 || PaletteCombo.SelectedIndex >= _blockIds.Count) return;
        _selectedBlockId = _blockIds[PaletteCombo.SelectedIndex];
        _selectedPaletteIndex = EnsurePaletteIndex(_selectedBlockId);
        AppContext.SetStatus($"当前方块：{_selectedBlockId}");
    }

    private int EnsurePaletteIndex(string id)
    {
        int idx = _struct.Palette.IndexOf(id);
        if (idx >= 0) return idx;
        _struct.Palette.Add(id);
        return _struct.Palette.Count - 1;
    }

    private static string Short(string id) => id.Replace("minecraft:", "");

    /// <summary>解析 "x,y,z" 键；损坏数据返回 false</summary>
    private static bool TryParseKey(string key, out int x, out int y, out int z)
    {
        x = y = z = 0;
        if (string.IsNullOrEmpty(key)) return false;
        var p = key.Split(',');
        if (p.Length != 3) return false;
        return int.TryParse(p[0], out x) && int.TryParse(p[1], out y) && int.TryParse(p[2], out z);
    }

    /// <summary>净化文件名（替换非法字符）</summary>
    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var s = new string((name ?? "structure").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "structure" : s;
    }

    private void AddPalette_Click(object sender, RoutedEventArgs e)
    {
        var id = CustomBlockBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(id)) return;
        if (!id.Contains(':')) id = "minecraft:" + id;
        _selectedBlockId = id;
        _selectedPaletteIndex = EnsurePaletteIndex(id);
        RefreshBlockList(id);
        AppContext.SetStatus($"已选择方块：{id}");
        UpdateInfo();
    }

    // ================= 操作 =================
    private void RotY_Click(object sender, RoutedEventArgs e) { _struct.RotateY(); RebuildBlocks(); UpdateInfo(); }
    private void RotX_Click(object sender, RoutedEventArgs e) { _struct.RotateX(); RebuildBlocks(); UpdateInfo(); }
    private void RotZ_Click(object sender, RoutedEventArgs e) { _struct.RotateZ(); RebuildBlocks(); UpdateInfo(); }
    private void MirrorX_Click(object sender, RoutedEventArgs e) { _struct.MirrorX(); RebuildBlocks(); UpdateInfo(); }
    private void MirrorZ_Click(object sender, RoutedEventArgs e) { _struct.MirrorZ(); RebuildBlocks(); UpdateInfo(); }

    private void CopyStruct_Click(object sender, RoutedEventArgs e) => CopyStructure();
    private void PasteStruct_Click(object sender, RoutedEventArgs e) => PasteStructure();

    private void CopyStructure()
    {
        _clipboard = _struct.Clone();
        AppContext.SetStatus("结构已复制到剪贴板（Ctrl+V 粘贴）。");
    }

    /// <summary>一键复制：把当前结构整体平移 1 格后合并，形成并排副本（不占用系统剪贴板）。</summary>
    private void DuplicateStruct_Click(object sender, RoutedEventArgs e) => DuplicateStructure();

    private void DuplicateStructure()
    {
        if (_struct.Blocks.Count == 0)
        {
            AppContext.SetStatus("结构为空，没有可复制的方块。");
            return;
        }
        int dx = _struct.SizeX < 64 ? 1 : 0;
        int dz = _struct.SizeZ < 64 ? 1 : 0;
        if (dx == 0 && dz == 0) { dx = -1; dz = -1; }   // 两个方向都到上限时向内偏移
        if (dx > 0) _struct.SizeX = Math.Min(64, _struct.SizeX + dx);
        if (dz > 0) _struct.SizeZ = Math.Min(64, _struct.SizeZ + dz);
        SizeXBox.Text = _struct.SizeX.ToString();
        SizeZBox.Text = _struct.SizeZ.ToString();

        var copy = new Dictionary<string, int>(_struct.Blocks);
        foreach (var (key, value) in copy)
        {
            if (value <= 0 || !TryParseKey(key, out int x, out int y, out int z)) continue;
            int nx = x + dx, nz = z + dz;
            if (nx < 0 || nz < 0 || nx >= _struct.SizeX || nz >= _struct.SizeZ) continue;
            _struct.Blocks[StructureData.Key(nx, y, nz)] = value;
        }
        UpdateSceneForSize();
        RebuildBlocks(); UpdateInfo();
        AppContext.SetStatus($"已原地复制一份（偏移 X{dx:+#;-#;0} / Z{dz:+#;-#;0}，重叠处覆盖）。");
    }

    private void View_KeyDown(object sender, KeyEventArgs e)
    {
        // 文本编辑时不抢 Ctrl+C/V
        if (Keyboard.FocusedElement is TextBox) return;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        switch (e.Key)
        {
            case Key.C: CopyStructure(); e.Handled = true; break;
            case Key.V: PasteStructure(); e.Handled = true; break;
            case Key.D: DuplicateStructure(); e.Handled = true; break;
        }
    }

    private void PasteStructure()
    {
        if (_clipboard == null) { MessageBox.Show("剪贴板中没有结构。"); return; }
        // 剪贴板与当前结构的调色板可能不同（先复制、再加载另一结构后粘贴）：
        // 先把剪贴板的调色板索引映射到当前调色板，避免粘贴后方块颜色/材质错位。
        var map = new int[_clipboard.Palette.Count];
        for (int i = 0; i < _clipboard.Palette.Count; i++)
        {
            var id = _clipboard.Palette[i];
            int idx = _struct.Palette.IndexOf(id);
            if (idx < 0) { _struct.Palette.Add(id); idx = _struct.Palette.Count - 1; }
            map[i] = idx;
        }
        // 尺寸必须收敛到本编辑器的 4..64 区间：结构文件允许 1..512，
        // 直接沿用会让画布/坐标轴跑到编辑范围外，下次点「应用尺寸」又会静默裁掉方块。
        _struct.SizeX = Math.Clamp(Math.Max(_struct.SizeX, _clipboard.SizeX), 4, 64);
        _struct.SizeY = Math.Clamp(Math.Max(_struct.SizeY, _clipboard.SizeY), 4, 64);
        _struct.SizeZ = Math.Clamp(Math.Max(_struct.SizeZ, _clipboard.SizeZ), 4, 64);

        var merged = new Dictionary<string, int>();
        int dropped = 0;
        foreach (var (k, v) in _clipboard.Blocks)
        {
            if (v <= 0) continue;
            if (!TryParseKey(k, out int x, out int y, out int z) ||
                x >= _struct.SizeX || y >= _struct.SizeY || z >= _struct.SizeZ) { dropped++; continue; }
            merged[k] = v < map.Length ? map[v] : v;
        }
        _struct.Blocks = merged;

        SizeXBox.Text = _struct.SizeX.ToString();
        SizeYBox.Text = _struct.SizeY.ToString();
        SizeZBox.Text = _struct.SizeZ.ToString();

        UpdateSceneForSize();   // 地面/边界框/坐标轴跟随新尺寸，否则会停在旧尺寸上
        RebuildBlocks(); UpdateInfo();
        _rig?.AnimateTo(_rig.Theta, _rig.Phi, FitDistance(), StructCenter(), 600);

        AppContext.SetStatus(dropped > 0
            ? $"结构已粘贴（合并）；{dropped} 个方块超出 4..64 的编辑范围，已丢弃。"
            : "结构已粘贴（合并）。");
    }

    private void ClearStruct_Click(object sender, RoutedEventArgs e)
    {
        if (_struct.Blocks.Count == 0) return;   // 空结构无需确认
        var r = MessageBox.Show($"确定清空当前结构的全部 {_struct.Blocks.Count} 个方块吗？\n（清空后可撤销不了，建议先「复制结构」备份）",
            "清空结构", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r != MessageBoxResult.Yes) return;
        _struct.Blocks.Clear();
        RebuildBlocks(); UpdateInfo();
        AppContext.SetStatus("结构已清空。");
    }

    private void ApplySize_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(SizeXBox.Text, out int sx)) _struct.SizeX = Math.Clamp(sx, 4, 64);
        if (int.TryParse(SizeYBox.Text, out int sy)) _struct.SizeY = Math.Clamp(sy, 4, 64);
        if (int.TryParse(SizeZBox.Text, out int sz)) _struct.SizeZ = Math.Clamp(sz, 4, 64);
        // 裁剪越界方块（键格式损坏的也一并清除）
        foreach (var k in _struct.Blocks.Keys.ToList())
        {
            if (!TryParseKey(k, out int x, out int y, out int z) ||
                x >= _struct.SizeX || y >= _struct.SizeY || z >= _struct.SizeZ)
                _struct.Blocks.Remove(k);
        }
        UpdateSceneForSize();
        RebuildBlocks(); UpdateInfo();
        _rig?.AnimateTo(_rig.Theta, _rig.Phi, FitDistance(), StructCenter(), 600);   // 尺寸变化后重新取景
    }

    private void UpdateInfo()
    {
        StructInfoText.Text = $"尺寸 {_struct.SizeX}×{_struct.SizeY}×{_struct.SizeZ} · 方块 {_struct.BlockCount} 个";
        var used = _struct.Blocks.Values.Where(v => v > 0 && v < _struct.Palette.Count).Distinct()
            .OrderBy(v => v).Select(v => _struct.Palette[v]).ToList();
        var list = new ObservableCollection<TextBlock>(used.Select(id =>
            new TextBlock { Text = Short(id), Margin = new Thickness(4, 2, 0, 2) }));
        UsedBlocksList.ItemsSource = list;
    }

    // ================= 存取 =================
    private void NewStruct_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new InputDialog("新结构名称", "MyStructure") { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        _struct.Name = dlg.Value;
        _struct.Blocks.Clear();
        RebuildBlocks(); UpdateInfo();
    }

    private void SaveStruct_Click(object sender, RoutedEventArgs e)
    {
        var p = AppContext.CurrentProject;
        if (p == null) return;
        try
        {
            var dir = AppContext.DirStructures(p);
            Directory.CreateDirectory(dir);
            // 自动命名：同名结构自动追加序号，避免静默覆盖
            var baseName = SanitizeFileName(_struct.Name);
            var uniqueName = AutoNaming.EnsureUnique(dir, baseName, ".mcstructure.json");
            var file = Path.Combine(dir, uniqueName + ".mcstructure.json");
            StructureSerializer.Save(_struct, file);
            AppContext.SetStatus(uniqueName == baseName
                ? $"结构已保存：{file}"
                : $"结构已保存（同名文件存在，自动命名为 {uniqueName}）：{file}");
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LoadStruct_Click(object sender, RoutedEventArgs e)
    {
        var p = AppContext.CurrentProject;
        var dir = p != null ? AppContext.DirStructures(p) : null;
        var dlg = new OpenFileDialog
        {
            Filter = "工作台结构 (*.mcstructure.json)|*.mcstructure.json|JSON (*.json)|*.json",
            InitialDirectory = dir != null && Directory.Exists(dir) ? dir : ""
        };
        if (dlg.ShowDialog() != true) return;
        var s = StructureSerializer.Load(dlg.FileName);
        if (s == null) { MessageBox.Show("无法解析结构文件。"); return; }
        CopyInto(s);
        AppContext.SetStatus($"结构已加载：{dlg.FileName}");
    }

    private void GenCommand_Click(object sender, RoutedEventArgs e)
    {
        var cmd = StructureSerializer.GeneratePlaceCommand(_struct);
        try { Clipboard.SetText(cmd); } catch { }
        MessageBox.Show($"放置指令（已复制到剪贴板）：\n\n{cmd}\n\n在游戏中使用结构方块保存同名结构后即可使用。",
            "放置指令", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}

namespace MCModCoder.Core.Simulation;

public enum SimBlock { Air, Wire, Torch, Lever, Lamp, RepeaterEast, RepeaterWest, RepeaterSouth, RepeaterNorth, SolidBlock, Button }

/// <summary>红石平面网格模拟器（信号强度 15 级衰减）</summary>
public class RedstoneGrid
{
    public int W { get; }
    public int H { get; }
    public SimBlock[,] Type { get; }
    /// <summary>信号强度 0-15</summary>
    public int[,] Strength { get; private set; }
    /// <summary>持久状态：拉杆是否开启、火把是否点亮、灯是否点亮</summary>
    public bool[,] OnState { get; private set; }
    public int[,] Timer { get; private set; }

    public RedstoneGrid(int w, int h)
    {
        W = Math.Clamp(w, 1, 256); H = Math.Clamp(h, 1, 256);   // 参数钳制，防御非法尺寸
        Type = new SimBlock[W, H];
        Strength = new int[W, H];
        OnState = new bool[W, H];
        Timer = new int[W, H];
    }

    public void Place(int x, int y, SimBlock t)
    {
        if (!In(x, y)) return;
        Type[x, y] = t;
        Timer[x, y] = 0;
        // 火把放下即为点亮状态；拉杆/按钮等默认关闭（与游戏一致）
        OnState[x, y] = t == SimBlock.Torch;
        Refresh();   // 立即重算，放置后无需等待下一 Tick 即可看到连线状态
    }

    public void Remove(int x, int y)
    {
        if (!In(x, y)) return;
        Type[x, y] = SimBlock.Air;
        OnState[x, y] = false;
        Timer[x, y] = 0;
        Refresh();   // 立即重算，避免擦除后旧强度残留一帧
    }

    /// <summary>点击交互（拉杆切换 / 按钮触发）</summary>
    public bool Interact(int x, int y)
    {
        if (!In(x, y)) return false;
        switch (Type[x, y])
        {
            case SimBlock.Lever:
                OnState[x, y] = !OnState[x, y];
                Refresh();
                return true;
            case SimBlock.Button:
                Timer[x, y] = 10; // 10 tick
                Refresh();
                return true;
            default:
                return false;
        }
    }

    /// <summary>旋转中继器朝向（东→南→西→北→东）。非中继器返回 false。</summary>
    public bool Rotate(int x, int y)
    {
        if (!In(x, y)) return false;
        var cur = Type[x, y];
        var next = cur switch
        {
            SimBlock.RepeaterEast => SimBlock.RepeaterSouth,
            SimBlock.RepeaterSouth => SimBlock.RepeaterWest,
            SimBlock.RepeaterWest => SimBlock.RepeaterNorth,
            SimBlock.RepeaterNorth => SimBlock.RepeaterEast,
            _ => cur
        };
        if (next == cur) return false;
        Type[x, y] = next;
        Refresh();
        return true;
    }

    /// <summary>推进一步（1 刻）。返回是否有变化。</summary>
    public bool Tick()
    {
        var oldStr = (int[,])Strength.Clone();
        var oldOn = (bool[,])OnState.Clone();
        var oldTimer = (int[,])Timer.Clone();

        // 1. 以当前火把输出求解一次组合网络，得到火把的输入信号
        var baseStr = Solve();

        // 2. 火把状态推进：仅当“把自身输出置 0 后仍有外部输入”时熄灭
        //    这样火把自身的导线不会反向把自己关掉，而真正的反相/环振仍能工作。
        var nextTorch = (bool[,])OnState.Clone();
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (Type[x, y] != SimBlock.Torch) continue;
                var sOff = OnState[x, y] ? Solve(x, y) : baseStr;
                nextTorch[x, y] = MaxEmitted(sOff, x, y) == 0;
            }
        Array.Copy(nextTorch, OnState, OnState.Length);

        // 3. 用新的火把状态重新求解，得到本刻最终强度（组合网络在 1 Tick 内稳定）
        Strength = Solve();

        // 4. 灯状态
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                if (Type[x, y] == SimBlock.Lamp)
                    OnState[x, y] = MaxEmitted(Strength, x, y) > 0;

        // 5. 按钮计时放在信号采集之后：保证按住满 10 Tick
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                if (Type[x, y] == SimBlock.Button && Timer[x, y] > 0)
                    Timer[x, y]--;

        // 变化检测（强度、灯/火把状态、按钮计时）
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (Strength[x, y] != oldStr[x, y]) return true;
                if (Type[x, y] == SimBlock.Lamp && OnState[x, y] != oldOn[x, y]) return true;
                if (Type[x, y] == SimBlock.Button && Timer[x, y] != oldTimer[x, y]) return true;
            }
        return false;
    }

    /// <summary>不推进时间，仅按当前状态重算强度与灯（放置/擦除/交互后即时反馈）。</summary>
    private void Refresh()
    {
        Strength = Solve();
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                if (Type[x, y] == SimBlock.Lamp)
                    OnState[x, y] = MaxEmitted(Strength, x, y) > 0;
    }

    /// <summary>
    /// 组合网络求解：固定拉杆/按钮/火把为电源，导线按“最大输入 - 1”衰减，
    /// 中继器按朝向整形，实心方块作为可充能导体。
    /// 使用工作队列做单调松弛（强度只会从 0 上升），无需迭代上限，大网格也不会被截断。
    /// offX/offY 用于火把自反馈判定时把指定火把临时视为熄灭。
    /// </summary>
    private int[,] Solve(int offX = -1, int offY = -1)
    {
        var s = new int[W, H];
        var inQueue = new bool[W, H];
        var queue = new Queue<int>();

        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                bool forcedOff = x == offX && y == offY;
                s[x, y] = Type[x, y] switch
                {
                    SimBlock.Lever when OnState[x, y] => 15,
                    SimBlock.Button when Timer[x, y] > 0 => 15,
                    SimBlock.Torch when OnState[x, y] && !forcedOff => 15,
                    _ => 0
                };
                queue.Enqueue(x * H + y);
                inQueue[x, y] = true;
            }

        while (queue.Count > 0)
        {
            int code = queue.Dequeue();
            int x = code / H, y = code % H;
            inQueue[x, y] = false;

            int nv = ComputeValue(s, x, y);
            if (nv <= s[x, y]) continue;
            s[x, y] = nv;

            // 强度提高后，正交邻居可能继续传播
            Enqueue(x - 1, y); Enqueue(x + 1, y); Enqueue(x, y - 1); Enqueue(x, y + 1);
        }
        return s;

        void Enqueue(int nx, int ny)
        {
            if (!In(nx, ny) || inQueue[nx, ny]) return;
            inQueue[nx, ny] = true;
            queue.Enqueue(nx * H + ny);
        }
    }

    /// <summary>按元件类型计算该格强度（电源格保持不变）。</summary>
    private int ComputeValue(int[,] s, int x, int y)
    {
        switch (Type[x, y])
        {
            case SimBlock.Wire:
            {
                int m = MaxEmitted(s, x, y);
                return m > 0 ? m - 1 : 0;
            }
            case SimBlock.RepeaterEast or SimBlock.RepeaterWest or SimBlock.RepeaterSouth or SimBlock.RepeaterNorth:
            {
                var (inX, inY, _, _) = RepeaterDirs(Type[x, y]);
                int nx = x + inX, ny = y + inY;
                int inStr = In(nx, ny) ? EmitStrength(s, nx, ny, x, y) : 0;
                return inStr > 0 ? 15 : 0;
            }
            case SimBlock.SolidBlock:
            {
                // 实心方块只被电源类元件充能，避免“方块↔导线”自环
                int m = 0;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (Math.Abs(dx) + Math.Abs(dy) != 1) continue;
                        int nx = x + dx, ny = y + dy;
                        if (!In(nx, ny)) continue;
                        var t = Type[nx, ny];
                        if (t == SimBlock.Lever || t == SimBlock.Button || t == SimBlock.Torch || IsRepeater(t))
                            m = Math.Max(m, EmitStrength(s, nx, ny, x, y));
                    }
                return m;
            }
            default:
                return s[x, y];
        }
    }

    /// <summary>正交邻居中能向 (x,y) 输出信号的最大强度（导线/中继器/火把/拉杆/按钮/实心方块）。</summary>
    private int MaxEmitted(int[,] s, int x, int y)
    {
        int m = 0;
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                if (Math.Abs(dx) + Math.Abs(dy) != 1) continue;   // 仅正交，去除斜向耦合
                int nx = x + dx, ny = y + dy;
                if (!In(nx, ny)) continue;
                m = Math.Max(m, EmitStrength(s, nx, ny, x, y));
            }
        return m;
    }

    /// <summary>源格 (sx,sy) 向目标格 (tx,ty) 输出的强度（含朝向约束）。</summary>
    private int EmitStrength(int[,] s, int sx, int sy, int tx, int ty)
    {
        var t = Type[sx, sy];
        switch (t)
        {
            case SimBlock.Air:
            case SimBlock.Lamp:
                return 0;   // 灯与空气不输出
            case SimBlock.RepeaterEast or SimBlock.RepeaterWest or SimBlock.RepeaterSouth or SimBlock.RepeaterNorth:
            {
                var (_, _, outX, outY) = RepeaterDirs(t);
                return sx + outX == tx && sy + outY == ty ? s[sx, sy] : 0;
            }
            case SimBlock.Torch:
                // 火把不直接给相邻火把供能，必须经导线/中继器
                return Type[tx, ty] == SimBlock.Torch ? 0 : s[sx, sy];
            default:
                return s[sx, sy];
        }
    }

    private static bool IsRepeater(SimBlock t) =>
        t is SimBlock.RepeaterEast or SimBlock.RepeaterWest or SimBlock.RepeaterSouth or SimBlock.RepeaterNorth;

    private (int inX, int inY, int outX, int outY) RepeaterDirs(SimBlock t) => t switch
    {
        SimBlock.RepeaterEast => (-1, 0, 1, 0),
        SimBlock.RepeaterWest => (1, 0, -1, 0),
        SimBlock.RepeaterSouth => (0, -1, 0, 1),
        SimBlock.RepeaterNorth => (0, 1, 0, -1),
        _ => (0, 0, 0, 0)
    };

    public bool In(int x, int y) => x >= 0 && y >= 0 && x < W && y < H;
}

/// <summary>实体行为模拟（游走 AI + 简单寻路回避）</summary>
public class EntitySimulator
{
    public class Entity
    {
        public double X, Y;
        public double DX, DY;
        public string Kind { get; set; } = "zombie";  // zombie / cow / sheep
        public int Age;
    }

    public List<Entity> Entities { get; } = new();
    private readonly Random _rng = new();

    public void Spawn(string kind, int count, int w, int h)
    {
        // 参数钳制：画布过小 / 数量异常时不再抛出 ArgumentOutOfRangeException
        w = Math.Max(3, w);
        h = Math.Max(3, h);
        count = Math.Clamp(count, 0, 500);
        for (int i = 0; i < count; i++)
        {
            double ang = _rng.NextDouble() * Math.PI * 2;
            Entities.Add(new Entity
            {
                X = _rng.Next(1, w - 1),
                Y = _rng.Next(1, h - 1),
                DX = Math.Cos(ang), DY = Math.Sin(ang),
                Kind = kind
            });
        }
    }

    /// <summary>步进：随机转向 + 边界反弹 + 同类聚集倾向</summary>
    public void Tick(int w, int h)
    {
        foreach (var e in Entities)
        {
            e.Age++;
            if (_rng.NextDouble() < 0.05)   // 随机转向
            {
                double ang = Math.Atan2(e.DY, e.DX) + (_rng.NextDouble() - 0.5) * 1.2;
                e.DX = Math.Cos(ang); e.DY = Math.Sin(ang);
            }
            e.X += e.DX * 0.15;
            e.Y += e.DY * 0.15;
            if (e.X < 0.5 || e.X > w - 0.5) { e.DX = -e.DX; e.X = Math.Clamp(e.X, 0.5, w - 0.5); }
            if (e.Y < 0.5 || e.Y > h - 0.5) { e.DY = -e.DY; e.Y = Math.Clamp(e.Y, 0.5, h - 0.5); }
        }
    }

    public void Clear() => Entities.Clear();
}

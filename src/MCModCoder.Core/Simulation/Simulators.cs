namespace MCModCoder.Core.Simulation;

/// <summary>
/// 红石平面网格元件。方向后缀统一表示「输出方向」，观察器同样遵守此约定
/// （箭头=输出侧，探测面在背面），避免中继器/比较器/观察器三套朝向各说各话。
/// </summary>
public enum SimBlock
{
    Air, Wire, Torch, Lever, Lamp,
    RepeaterEast, RepeaterWest, RepeaterSouth, RepeaterNorth,
    SolidBlock, Button,
    // ↓ 后续补齐的元件（追加在末尾，保持既有枚举值不变）
    RedstoneBlock,
    ComparatorEast, ComparatorWest, ComparatorSouth, ComparatorNorth,
    ObserverEast, ObserverWest, ObserverSouth, ObserverNorth
}

/// <summary>
/// 红石平面网格模拟器（信号 15 级衰减）。
///
/// 与真实红石对齐的语义包括：
/// - 强充能 / 弱充能分离：中继器、比较器、火把、拉杆、按钮、红石块「强充能」相邻实心方块，
///   强充能方块可以向相邻导线供电；导线只能「弱充能」方块，弱充能方块可驱动火把/中继器/比较器/灯，
///   但不能继续给导线供电（这就是经典的「导线→方块→导线不通」规则）。
/// - 中继器：只从背面取输入，输出恒为 15，带 1-4 刻延迟，可被侧面通电的中继器/比较器**锁存**。
/// - 比较器：比较模式（rear ≥ side 输出 rear，否则 0）与减法模式（max(0, rear - side)），
///   输出为模拟量而非固定 15，同样可被锁存。
/// - 观察器：探测**方块状态签名**的变化（元件类型/开关/输出量），触发 1 刻脉冲；
///   不把「信号强度变化」当作状态变化（与原版一致：导线强度变化不触发观察器）。
/// - 红石块：恒定 15 的电源。
/// </summary>
public class RedstoneGrid
{
    public int W { get; }
    public int H { get; }
    public SimBlock[,] Type { get; }
    /// <summary>信号强度 0-15（导线/元件的显示强度；实心方块显示强充能值，无强充能时显示弱充能值）</summary>
    public int[,] Strength { get; private set; }
    /// <summary>持久状态：拉杆是否开启、火把是否点亮、灯是否点亮</summary>
    public bool[,] OnState { get; private set; }
    public int[,] Timer { get; private set; }
    /// <summary>中继器的当前输出状态（与输入解耦，带延迟）</summary>
    public bool[,] RepeaterPowered { get; private set; }
    /// <summary>中继器状态切换倒计时</summary>
    public int[,] RepeaterTimer { get; private set; }

    // ---- 比较器 ----
    /// <summary>比较器输出（0-15，模拟量）</summary>
    public int[,] ComparatorOutput { get; private set; }
    /// <summary>比较器是否为减法模式（否则为比较模式）</summary>
    public bool[,] ComparatorSubtract { get; private set; }

    // ---- 观察器 ----
    /// <summary>观察器剩余脉冲刻数（1 表示本刻输出）</summary>
    public int[,] ObserverPulse { get; private set; }
    /// <summary>上一刻的方块状态签名，用于探测「状态变化」</summary>
    private int[,] _lastToken;

    // ---- 强/弱充能缓存（每次 Solve 重算）----
    /// <summary>实心方块的强充能值（可驱动相邻导线）</summary>
    private int[,] _strong;
    /// <summary>实心方块的弱充能值（仅可驱动火把/中继器/比较器/灯，不能驱动导线）</summary>
    private int[,] _weak;

    private int _repeaterDelay = 1;
    /// <summary>中继器延迟（刻，1-4），模拟原版中继器的档位</summary>
    public int RepeaterDelay
    {
        get => _repeaterDelay;
        set => _repeaterDelay = Math.Clamp(value, 1, 4);
    }

    public RedstoneGrid(int w, int h)
    {
        W = Math.Clamp(w, 1, 256); H = Math.Clamp(h, 1, 256);   // 参数钳制，防御非法尺寸
        Type = new SimBlock[W, H];
        Strength = new int[W, H];
        OnState = new bool[W, H];
        Timer = new int[W, H];
        RepeaterPowered = new bool[W, H];
        RepeaterTimer = new int[W, H];
        ComparatorOutput = new int[W, H];
        ComparatorSubtract = new bool[W, H];
        ObserverPulse = new int[W, H];
        _lastToken = new int[W, H];
        _strong = new int[W, H];
        _weak = new int[W, H];
    }

    public void Place(int x, int y, SimBlock t)
    {
        if (!In(x, y)) return;
        Type[x, y] = t;
        Timer[x, y] = 0;
        // 火把放下即为点亮状态；拉杆/按钮等默认关闭（与游戏一致）
        OnState[x, y] = t == SimBlock.Torch;
        // 新中继器/比较器默认未通电，由下一 Tick 根据背面输入决定
        RepeaterPowered[x, y] = false;
        RepeaterTimer[x, y] = 0;
        ComparatorOutput[x, y] = 0;
        ObserverPulse[x, y] = 0;
        Refresh();   // 立即重算，放置后无需等待下一 Tick 即可看到连线状态
        ResyncTokens();   // 放置本身不应立刻触发观察器
    }

    public void Remove(int x, int y)
    {
        if (!In(x, y)) return;
        Type[x, y] = SimBlock.Air;
        OnState[x, y] = false;
        Timer[x, y] = 0;
        RepeaterPowered[x, y] = false;
        RepeaterTimer[x, y] = 0;
        ComparatorOutput[x, y] = 0;
        ComparatorSubtract[x, y] = false;
        ObserverPulse[x, y] = 0;
        Refresh();   // 立即重算，避免擦除后旧强度残留一帧
        ResyncTokens();
    }

    /// <summary>点击交互（拉杆切换 / 按钮触发 / 比较器切换模式）</summary>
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

    /// <summary>切换比较器的比较/减法模式（原版左键点击比较器的行为）</summary>
    public bool ToggleComparatorMode(int x, int y)
    {
        if (!In(x, y) || !IsComparator(Type[x, y])) return false;
        ComparatorSubtract[x, y] = !ComparatorSubtract[x, y];
        Refresh();
        return true;
    }

    /// <summary>旋转方向性元件朝向（东→南→西→北→东）。非方向性元件返回 false。</summary>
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

            SimBlock.ComparatorEast => SimBlock.ComparatorSouth,
            SimBlock.ComparatorSouth => SimBlock.ComparatorWest,
            SimBlock.ComparatorWest => SimBlock.ComparatorNorth,
            SimBlock.ComparatorNorth => SimBlock.ComparatorEast,

            SimBlock.ObserverEast => SimBlock.ObserverSouth,
            SimBlock.ObserverSouth => SimBlock.ObserverWest,
            SimBlock.ObserverWest => SimBlock.ObserverNorth,
            SimBlock.ObserverNorth => SimBlock.ObserverEast,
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
        var oldRepTimer = (int[,])RepeaterTimer.Clone();
        var oldCompOut = (int[,])ComparatorOutput.Clone();

        // 1. 以当前输出求解一次组合网络（同时算出强/弱充能），得到火把的输入信号
        Solve();

        // 2. 火把状态推进：仅当“把自身输出置 0 后仍有外部输入”时熄灭
        //    这样火把自身的导线不会反向把自己关掉，而真正的反相/环振仍能工作。
        var nextTorch = (bool[,])OnState.Clone();
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (Type[x, y] != SimBlock.Torch) continue;
                var sOff = OnState[x, y] ? Solve(x, y) : Strength;
                nextTorch[x, y] = MaxEmitted(sOff, x, y) == 0;
            }
        Array.Copy(nextTorch, OnState, OnState.Length);

        // 3. 中继器状态推进：只看背面输入，输出由 RepeaterPowered 保持，
        //    换向/断信号都要经过 1-4 刻延迟。求解时抑制自身输出，避免自锁环。
        //    被侧面通电的中继器/比较器锁存时冻结状态（原版 locking）。
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (!IsRepeater(Type[x, y])) continue;
                if (IsLocked(x, y)) { RepeaterTimer[x, y] = 0; continue; }
                var (inX, inY, _, _) = Dirs(Type[x, y]);
                var sOff = Solve(x, y);
                int nx = x + inX, ny = y + inY;
                int inStr = In(nx, ny) ? EmitStrength(sOff, nx, ny, x, y) : 0;
                bool desired = inStr > 0;
                if (desired == RepeaterPowered[x, y])
                {
                    RepeaterTimer[x, y] = 0;
                    continue;
                }
                int elapsed = RepeaterTimer[x, y] + 1;
                if (elapsed >= RepeaterDelay)
                {
                    RepeaterPowered[x, y] = desired;
                    RepeaterTimer[x, y] = 0;
                }
                else
                {
                    RepeaterTimer[x, y] = elapsed;
                }
            }

        // 4. 比较器：背面取模拟量，两侧选较大值参与比较/减法；输出带 1 刻延迟，可被锁存。
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (!IsComparator(Type[x, y])) continue;
                if (IsLocked(x, y)) continue;
                var (inX, inY, outX, outY) = Dirs(Type[x, y]);
                var sOff = Solve(x, y);

                int rear = In(x + inX, y + inY) ? EmitStrength(sOff, x + inX, y + inY, x, y) : 0;
                int side1 = In(x - outY, y + outX) ? EmitStrength(sOff, x - outY, y + outX, x, y) : 0;
                int side2 = In(x + outY, y - outX) ? EmitStrength(sOff, x + outY, y - outX, x, y) : 0;
                int side = Math.Max(side1, side2);

                int desired = ComparatorSubtract[x, y]
                    ? Math.Max(0, rear - side)
                    : (side > rear ? 0 : rear);

                // 比较器延迟为 1 刻：与中继器 delay=1 的语义保持一致
                if (desired != ComparatorOutput[x, y]) ComparatorOutput[x, y] = desired;
            }

        // 5. 用新的火把/中继器/比较器状态重新求解，得到本刻最终强度
        Strength = Solve();

        // 6. 灯状态
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                if (Type[x, y] == SimBlock.Lamp)
                    OnState[x, y] = MaxEmitted(Strength, x, y) > 0;

        // 7. 计时器递减：按钮（保证按住满 10 刻）、观察器脉冲（本刻已输出过，故现在清零 → 恰好 1 刻）
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (Type[x, y] == SimBlock.Button && Timer[x, y] > 0) Timer[x, y]--;
                if (IsObserver(Type[x, y]) && ObserverPulse[x, y] > 0) ObserverPulse[x, y]--;
            }

        // 8. 观察器：比较被探测格的「方块状态签名」，变化即触发 1 刻脉冲（下一 Tick 生效）
        var changed = CollectStateChanges();
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (!IsObserver(Type[x, y])) continue;
                var (wx, wy, _, _) = Dirs(Type[x, y]);   // 探测面在输入侧（与输出方向相反）
                int ox = x + wx, oy = y + wy;
                if (In(ox, oy) && changed[ox, oy]) ObserverPulse[x, y] = 1;
            }

        // 变化检测（强度、灯/火把状态、按钮/中继器/比较器计时与输出）
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (Strength[x, y] != oldStr[x, y]) return true;
                if (Type[x, y] == SimBlock.Lamp && OnState[x, y] != oldOn[x, y]) return true;
                if (Type[x, y] == SimBlock.Button && Timer[x, y] != oldTimer[x, y]) return true;
                if (IsRepeater(Type[x, y]) && RepeaterTimer[x, y] != oldRepTimer[x, y]) return true;
                if (IsComparator(Type[x, y]) && ComparatorOutput[x, y] != oldCompOut[x, y]) return true;
            }
        return false;
    }

    /// <summary>比较状态签名，返回「本刻发生变化的格子」，并刷新签名基线。</summary>
    private bool[,] CollectStateChanges()
    {
        var changed = new bool[W, H];
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                int tk = TokenAt(x, y);
                if (tk != _lastToken[x, y]) changed[x, y] = true;
                _lastToken[x, y] = tk;
            }
        return changed;
    }

    /// <summary>把当前状态当作基线（放置/擦除后调用，避免"刚放下就被自己的邻居报警"）。</summary>
    private void ResyncTokens()
    {
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                _lastToken[x, y] = TokenAt(x, y);
    }

    /// <summary>方块状态签名：类型 + 开关态 + 中继器输出 + 比较器输出/模式。刻意不含信号强度。</summary>
    private int TokenAt(int x, int y)
    {
        if (Type[x, y] == SimBlock.Air) return 0;
        unchecked
        {
            int h = 17;
            h = h * 31 + (int)Type[x, y];
            h = h * 31 + (OnState[x, y] ? 1 : 0);
            h = h * 31 + (RepeaterPowered[x, y] ? 1 : 0);
            h = h * 31 + ComparatorOutput[x, y];
            h = h * 31 + (ComparatorSubtract[x, y] ? 1 : 0);
            return h;
        }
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
    /// 组合网络求解：先算实心方块的强充能，再让导线单调松弛传播，
    /// 最后用导线反推方块的弱充能。
    /// supX/supY 用于临时抑制某一格自身的输出（火把自反馈判定、中继器/比较器取输入时避免自锁）。
    /// 使用工作队列做单调松弛（强度只会从 0 上升），无需迭代上限，大网格也不会被截断。
    /// </summary>
    private int[,] Solve(int supX = -1, int supY = -1)
    {
        ComputeStrong(supX, supY);

        var s = new int[W, H];
        var inQueue = new bool[W, H];
        var queue = new Queue<int>();

        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                bool suppressed = x == supX && y == supY;
                s[x, y] = FixedEmit(x, y, suppressed);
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

        ComputeWeak(s);

        // 实心方块的显示强度：有强充能显示强充能，否则显示弱充能（便于观察电路）
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                if (Type[x, y] == SimBlock.SolidBlock)
                    s[x, y] = Math.Max(_strong[x, y], _weak[x, y]);

        return s;

        void Enqueue(int nx, int ny)
        {
            if (!In(nx, ny) || inQueue[nx, ny]) return;
            inQueue[nx, ny] = true;
            queue.Enqueue(nx * H + ny);
        }
    }

    /// <summary>该格的固定输出（电源类元件）；导线与方块的强度由传播得出。</summary>
    private int FixedEmit(int x, int y, bool suppressed)
    {
        switch (Type[x, y])
        {
            case SimBlock.Lever:
                return OnState[x, y] ? 15 : 0;
            case SimBlock.Button:
                return Timer[x, y] > 0 ? 15 : 0;
            case SimBlock.Torch:
                return OnState[x, y] && !suppressed ? 15 : 0;
            case SimBlock.RedstoneBlock:
                return 15;
            case SimBlock.RepeaterEast or SimBlock.RepeaterWest or SimBlock.RepeaterSouth or SimBlock.RepeaterNorth:
                return RepeaterPowered[x, y] && !suppressed ? 15 : 0;
            case SimBlock.ComparatorEast or SimBlock.ComparatorWest or SimBlock.ComparatorSouth or SimBlock.ComparatorNorth:
                return suppressed ? 0 : ComparatorOutput[x, y];
            case SimBlock.ObserverEast or SimBlock.ObserverWest or SimBlock.ObserverSouth or SimBlock.ObserverNorth:
                return ObserverPulse[x, y] > 0 && !suppressed ? 15 : 0;
            case SimBlock.SolidBlock:
                return _strong[x, y];
            default:
                return 0;
        }
    }

    /// <summary>实心方块的强充能：只有「点进来」的电源类元件能强充能它（导线不行）。</summary>
    private void ComputeStrong(int supX, int supY)
    {
        _strong = new int[W, H];
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (Type[x, y] != SimBlock.SolidBlock) continue;
                int m = 0;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (Math.Abs(dx) + Math.Abs(dy) != 1) continue;
                        int nx = x + dx, ny = y + dy;
                        if (!In(nx, ny)) continue;
                        m = Math.Max(m, StrongEmit(nx, ny, x, y, supX, supY));
                    }
                _strong[x, y] = m;
            }
    }

    /// <summary>源格是否能向目标方块强充能，以及充能值。</summary>
    private int StrongEmit(int sx, int sy, int tx, int ty, int supX, int supY)
    {
        bool suppressed = sx == supX && sy == supY;
        switch (Type[sx, sy])
        {
            case SimBlock.Lever:
                return OnState[sx, sy] ? 15 : 0;
            case SimBlock.Button:
                return Timer[sx, sy] > 0 ? 15 : 0;
            case SimBlock.Torch:
                return OnState[sx, sy] && !suppressed ? 15 : 0;
            case SimBlock.RedstoneBlock:
                return 15;
            case SimBlock.RepeaterEast or SimBlock.RepeaterWest or SimBlock.RepeaterSouth or SimBlock.RepeaterNorth:
            {
                if (suppressed || !RepeaterPowered[sx, sy]) return 0;
                var (_, _, ox, oy) = Dirs(Type[sx, sy]);
                return sx + ox == tx && sy + oy == ty ? 15 : 0;
            }
            case SimBlock.ComparatorEast or SimBlock.ComparatorWest or SimBlock.ComparatorSouth or SimBlock.ComparatorNorth:
            {
                if (suppressed) return 0;
                var (_, _, ox, oy) = Dirs(Type[sx, sy]);
                return sx + ox == tx && sy + oy == ty ? ComparatorOutput[sx, sy] : 0;
            }
            case SimBlock.ObserverEast or SimBlock.ObserverWest or SimBlock.ObserverSouth or SimBlock.ObserverNorth:
            {
                if (suppressed || ObserverPulse[sx, sy] <= 0) return 0;
                var (_, _, ox, oy) = Dirs(Type[sx, sy]);
                return sx + ox == tx && sy + oy == ty ? 15 : 0;
            }
            default:
                return 0;
        }
    }

    /// <summary>弱充能：相邻导线给出的强度。弱充能可驱动火把/中继器/比较器/灯，但不能再传给导线。</summary>
    private void ComputeWeak(int[,] s)
    {
        _weak = new int[W, H];
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
            {
                if (Type[x, y] != SimBlock.SolidBlock) continue;
                int m = 0;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (Math.Abs(dx) + Math.Abs(dy) != 1) continue;
                        int nx = x + dx, ny = y + dy;
                        if (!In(nx, ny) || Type[nx, ny] != SimBlock.Wire) continue;
                        m = Math.Max(m, s[nx, ny]);
                    }
                _weak[x, y] = m;
            }
    }

    /// <summary>按元件类型计算该格强度（电源格与方块保持不变，只有导线会被邻居抬高）。</summary>
    private int ComputeValue(int[,] s, int x, int y)
    {
        switch (Type[x, y])
        {
            case SimBlock.Wire:
            {
                int m = MaxEmitted(s, x, y);
                return m > 0 ? m - 1 : 0;
            }
            case SimBlock.SolidBlock:
                // 传播阶段只认强充能（弱充能不参与导线供电，否则会出现「导线→方块→导线」的错误连通）
                return _strong[x, y];
            default:
                return s[x, y];
        }
    }

    /// <summary>正交邻居中能向 (x,y) 输出信号的最大强度（导线/中继器/比较器/观察器/火把/拉杆/按钮/方块）。</summary>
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
            case SimBlock.ComparatorEast or SimBlock.ComparatorWest or SimBlock.ComparatorSouth or SimBlock.ComparatorNorth:
            {
                var (_, _, outX, outY) = Dirs(t);
                return sx + outX == tx && sy + outY == ty ? s[sx, sy] : 0;
            }
            case SimBlock.ObserverEast or SimBlock.ObserverWest or SimBlock.ObserverSouth or SimBlock.ObserverNorth:
            {
                var (_, _, outX, outY) = Dirs(t);
                return sx + outX == tx && sy + outY == ty ? s[sx, sy] : 0;
            }
            case SimBlock.Torch:
                // 火把不直接给相邻火把供能，必须经导线/中继器
                return Type[tx, ty] == SimBlock.Torch ? 0 : s[sx, sy];
            default:
                // 导线、拉杆、按钮、红石块、实心方块（含弱充能显示值）
                return s[sx, sy];
        }
    }

    private static bool IsRepeater(SimBlock t) =>
        t is SimBlock.RepeaterEast or SimBlock.RepeaterWest or SimBlock.RepeaterSouth or SimBlock.RepeaterNorth;

    private static bool IsComparator(SimBlock t) =>
        t is SimBlock.ComparatorEast or SimBlock.ComparatorWest or SimBlock.ComparatorSouth or SimBlock.ComparatorNorth;

    private static bool IsObserver(SimBlock t) =>
        t is SimBlock.ObserverEast or SimBlock.ObserverWest or SimBlock.ObserverSouth or SimBlock.ObserverNorth;

    /// <summary>方向性元件（中继器/比较器/观察器）</summary>
    public static bool IsDirectional(SimBlock t) => IsRepeater(t) || IsComparator(t) || IsObserver(t);

    /// <summary>方向性元件取朝向；in 为输入（对观察器即被探测面），out 为输出方向。</summary>
    private static (int inX, int inY, int outX, int outY) Dirs(SimBlock t) => t switch
    {
        SimBlock.RepeaterEast or SimBlock.ComparatorEast or SimBlock.ObserverEast => (-1, 0, 1, 0),
        SimBlock.RepeaterWest or SimBlock.ComparatorWest or SimBlock.ObserverWest => (1, 0, -1, 0),
        SimBlock.RepeaterSouth or SimBlock.ComparatorSouth or SimBlock.ObserverSouth => (0, -1, 0, 1),
        SimBlock.RepeaterNorth or SimBlock.ComparatorNorth or SimBlock.ObserverNorth => (0, 1, 0, -1),
        _ => (0, 0, 0, 0)
    };

    /// <summary>
    /// 锁存判定：中继器/比较器被「侧面指向自己」的通电中继器或非零比较器锁住时，
    /// 输出状态冻结（原版 locking）。
    /// </summary>
    private bool IsLocked(int x, int y)
    {
        var t = Type[x, y];
        if (!IsRepeater(t) && !IsComparator(t)) return false;
        var (_, _, outX, outY) = Dirs(t);

        // 两个垂直于前后轴的侧面
        var sides = new (int sx, int sy)[] { (-outY, outX), (outY, -outX) };

        foreach (var (sx, sy) in sides)
        {
            int nx = x + sx, ny = y + sy;
            if (!In(nx, ny)) continue;
            var nt = Type[nx, ny];
            bool powered = IsRepeater(nt) ? RepeaterPowered[nx, ny]
                         : IsComparator(nt) && ComparatorOutput[nx, ny] > 0;
            if (!powered) continue;
            var (_, _, nox, noy) = Dirs(nt);
            if (nx + nox == x && ny + noy == y) return true;   // 输出正指向本元件的侧面
        }
        return false;
    }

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

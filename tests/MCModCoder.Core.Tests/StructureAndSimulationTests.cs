using MCModCoder.Core.Models;
using MCModCoder.Core.Serialization;
using MCModCoder.Core.Simulation;

namespace MCModCoder.Core.Tests;

public class StructureAndSimulationTests
{
    [Fact]
    public void RotateY_FourTimes_RestoresOriginalBlockAndSize()
    {
        var s = new StructureData { Name = "t", SizeX = 4, SizeY = 4, SizeZ = 4 };
        s.Set(0, 1, 0, 2);

        s.RotateY(); s.RotateY(); s.RotateY(); s.RotateY();

        Assert.Equal(1, s.BlockCount);
        Assert.Equal(2, s.Get(0, 1, 0));
        Assert.Equal(4, s.SizeX);
        Assert.Equal(4, s.SizeZ);
    }

    [Fact]
    public void MirrorX_Twice_RestoresOriginalBlock()
    {
        var s = new StructureData { SizeX = 5, SizeY = 3, SizeZ = 3 };
        s.Set(1, 1, 1, 3);

        s.MirrorX(); s.MirrorX();

        Assert.Equal(3, s.Get(1, 1, 1));
    }

    [Fact]
    public void Clone_IsIndependentCopy()
    {
        var s = new StructureData();
        s.Set(2, 2, 2, 5);

        var clone = s.Clone();
        clone.Set(2, 2, 2, 6);

        Assert.Equal(5, s.Get(2, 2, 2));
        Assert.Equal(6, clone.Get(2, 2, 2));
        Assert.Contains("副本", clone.Name);
    }

    [Fact]
    public void RotateY_IgnoresMalformedBlockKeys()
    {
        var s = new StructureData();
        s.Blocks["bad-key"] = 2;

        s.RotateY();

        Assert.Equal(0, s.BlockCount);
    }

    [Fact]
    public void StructureSerializer_Roundtrip_PreservesBlocks()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var path = Path.Combine(root, "structure.json");
            var s = new StructureData { Name = "house", SizeX = 6, SizeY = 6, SizeZ = 6 };
            s.Set(1, 2, 3, 4);
            s.Set(5, 5, 5, 7);

            StructureSerializer.Save(s, path);
            var back = StructureSerializer.Load(path);

            Assert.NotNull(back);
            Assert.Equal("house", back!.Name);
            Assert.Equal(2, back.BlockCount);
            Assert.Equal(4, back.Get(1, 2, 3));
            Assert.Equal(7, back.Get(5, 5, 5));
        }
        finally
        {
            TestSupport.DeleteTempDir(root);
        }
    }

    [Fact]
    public void Redstone_LeverStartsOff_ThenPowersWireAndLamp()
    {
        var grid = new RedstoneGrid(7, 3);
        grid.Place(0, 1, SimBlock.Lever);
        grid.Place(1, 1, SimBlock.Wire);
        grid.Place(2, 1, SimBlock.Wire);
        grid.Place(3, 1, SimBlock.Lamp);

        // 新放置的拉杆默认关闭（与游戏一致）
        grid.Tick();
        Assert.False(grid.OnState[3, 1]);

        grid.Interact(0, 1);   // 点击开启
        grid.Tick();
        Assert.True(grid.OnState[3, 1]);

        grid.Interact(0, 1);   // 再点击关闭
        grid.Tick();
        Assert.False(grid.OnState[3, 1]);
    }

    [Fact]
    public void Redstone_SignalAttenuatesOnePerWireBlock()
    {
        var grid = new RedstoneGrid(5, 1);
        grid.Place(0, 0, SimBlock.Lever);
        grid.Place(1, 0, SimBlock.Wire);
        grid.Place(2, 0, SimBlock.Wire);

        grid.Interact(0, 0);   // 拉杆默认关闭，先打开
        grid.Tick();

        Assert.Equal(15, grid.Strength[0, 0]);
        Assert.Equal(14, grid.Strength[1, 0]);
        Assert.Equal(13, grid.Strength[2, 0]);
    }

    [Fact]
    public void Redstone_TorchLightsLampByDefault()
    {
        var grid = new RedstoneGrid(5, 3);
        grid.Place(0, 1, SimBlock.Torch);
        grid.Place(1, 1, SimBlock.Wire);
        grid.Place(2, 1, SimBlock.Lamp);

        grid.Tick();

        Assert.True(grid.OnState[2, 1]);
    }

    [Fact]
    public void Redstone_ButtonTurnsOffAfterTimerExpires()
    {
        var grid = new RedstoneGrid(3, 1);
        grid.Place(0, 0, SimBlock.Button);
        grid.Place(1, 0, SimBlock.Lamp);

        grid.Interact(0, 0);
        grid.Tick();
        Assert.True(grid.OnState[1, 0]);

        for (int i = 0; i < 11; i++) grid.Tick();
        Assert.False(grid.OnState[1, 0]);
    }

    [Fact]
    public void Redstone_GridSizeIsClamped()
    {
        var small = new RedstoneGrid(0, 0);
        var huge = new RedstoneGrid(999, 999);

        Assert.Equal(1, small.W);
        Assert.Equal(256, huge.W);
    }
}

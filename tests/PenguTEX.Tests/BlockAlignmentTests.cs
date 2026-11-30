using PenguTEX.Assets;
using PenguTEX.Core;
using PenguTEX.Imaging;

namespace PenguTEX.Tests;

// Direct3D refuses a block-compressed texture whose top level is not a multiple of 4 in both dimensions, so the game
// never loads it. No plan may produce one from a source that could be loaded.
public sealed class BlockAlignmentTests
{
    private static Policy Capped(int maximum) => Policy.Preset("balanced") with
    { Maximum = maximum, NormalMaximum = maximum, MaterialMaximum = maximum, HeightMaximum = maximum, CompleteKnownMaterials = false };

    private static PlanItem PlanOne(Fixture f, byte[] dds, Policy policy)
    {
        f.File("source/textures/a.dds", dds);
        return Assert.Single(Planner.Analyze(CatalogLoader.Load(new(Folder: f.Dir("source"))), policy).Items);
    }

    private static void AssertLoadable(PlanItem item)
    {
        var output = item.OutputInfo!;
        if (output.IsBlockCompressed && item.Input!.BlockAlignedAt(0))
            Assert.True(Dds.BlockAligned(item.TargetWidth, item.TargetHeight), $"{output.Format} {item.TargetWidth}×{item.TargetHeight}: {item.Reason}");
    }

    [Fact] public void BlockAlignmentNeedsBothDimensionsMultiplesOfFour()
    {
        Assert.True(Dds.BlockAligned(4, 4)); Assert.True(Dds.BlockAligned(1920, 1116));
        Assert.False(Dds.BlockAligned(1920, 1118)); Assert.False(Dds.BlockAligned(517, 512)); Assert.False(Dds.BlockAligned(2, 2));
        var info = Dds.Inspect(new MemoryStream(Fixture.Dds(40, 40))).Info;
        Assert.Equal((true, true, false), (info.BlockAlignedAt(0), info.BlockAlignedAt(1), info.BlockAlignedAt(2)));
    }

    [Theory] [InlineData(20, 14)] [InlineData(18, 16)] [InlineData(30, 30)]
    public void UnalignedUncompressedSourceIsNotEncoded(int width, int height)
    {
        using var f = new Fixture(); var item = PlanOne(f, Fixture.RawDds(width, height), Capped(64));
        Assert.Null(item.OutputFormat); Assert.NotEqual(TextureOperation.Encode, item.Operation);
        Assert.Contains("not a multiple of 4", item.Reason); AssertLoadable(item);
    }

    [Fact] public void AlignedUncompressedSourceIsStillEncoded()
    {
        using var f = new Fixture(); var item = PlanOne(f, Fixture.RawDds(20, 16), Capped(64));
        Assert.Equal((TextureOperation.Encode, "BC7"), (item.Operation, item.OutputFormat)); AssertLoadable(item);
    }

    [Fact] public void ReducedUncompressedSourceIsEncodedOnlyWhenTheRetainedLevelIsAligned()
    {
        using var f = new Fixture();
        // 40×24 capped at 16 keeps mip 2, 10×6: still reduced, but left uncompressed.
        var item = PlanOne(f, Fixture.RawDds(40, 24), Capped(16));
        Assert.Equal((Decision.Reduce, TextureOperation.MipCopy, 2, 10, 6), (item.Decision, item.Operation, item.DropMips, item.TargetWidth, item.TargetHeight));
        Assert.Null(item.OutputFormat);
        // 40×24 capped at 32 keeps mip 1, 20×12, which can be compressed.
        using var g = new Fixture(); var aligned = PlanOne(g, Fixture.RawDds(40, 24), Capped(32));
        Assert.Equal((TextureOperation.Encode, 1, 20, 12), (aligned.Operation, aligned.DropMips, aligned.TargetWidth, aligned.TargetHeight));
    }

    [Fact] public void BlockCompressedSourceRetainsTheSmallestAlignedLevel()
    {
        // 40×40 capped at 8 would keep mip 3, 5×5; mip 2 (10×10) fails too, so mip 1, 20×20, is the smallest level the game can load.
        using var f = new Fixture(); var item = PlanOne(f, Fixture.Dds(40, 40), Capped(8));
        Assert.Equal((Decision.Reduce, 1, 20, 20), (item.Decision, item.DropMips, item.TargetWidth, item.TargetHeight));
        Assert.StartsWith("Mip 3 is 5×5, not a multiple of 4", item.Reason); AssertLoadable(item);
    }

    [Fact] public void BlockCompressedSourceWithNoAlignedSmallerLevelKeepsItsSize()
    {
        // 36×36: 18×18 and 9×9 both fail, as 5556×5556 does at every level below the top.
        using var f = new Fixture(); var item = PlanOne(f, Fixture.Dds(36, 36), Capped(16));
        Assert.Equal((Decision.Keep, 0, 36, 36), (item.Decision, item.DropMips, item.TargetWidth, item.TargetHeight));
        Assert.Contains("original size is kept", item.Reason);
    }

    [Fact] public void BlockCompressedSourceAlreadyUnalignedIsLeftAsItWas()
    {
        using var f = new Fixture(); var item = PlanOne(f, Fixture.Dds(18, 18), Capped(16));
        Assert.Equal((Decision.Keep, 0), (item.Decision, item.DropMips));
    }

    [Fact] public void MipCompletionKeepsAlignedLevelsForBothSourceKinds()
    {
        var complete = new PathRule("*", CompleteMipChain: true, Semantic: TextureSemantic.SrgbColor);
        // Uncompressed 517×513-style source: completed, but left uncompressed.
        using var f = new Fixture(); var raw = PlanOne(f, Fixture.RawDds(22, 18, mipCount: 1), Capped(64) with { Rules = [complete] });
        Assert.Equal((Decision.Rebuild, TextureOperation.CompleteMips), (raw.Decision, raw.Operation));
        Assert.Null(raw.OutputFormat); Assert.Contains("not a multiple of 4", raw.Reason);
        // Block-compressed 516×512-style source with an incomplete chain capped to an unaligned level: retains mip 1.
        using var g = new Fixture(); var bc = PlanOne(g, Fixture.Dds(40, 40, mipCount: 1), Capped(8) with { Rules = [complete] });
        Assert.Equal((Decision.Rebuild, 1, 20, 20), (bc.Decision, bc.DropMips, bc.TargetWidth, bc.TargetHeight));
        Assert.Contains("Mip 3 is 5×5", bc.Reason); AssertLoadable(bc);
    }

    [Fact] public void BuiltOutputOfAnUnalignedLevelStaysUncompressed()
    {
        // 40×24 capped at 16 keeps 10×6: the output is written, reduced, and uncompressed.
        using var f = new Fixture(); f.File("source/textures/a.dds", Fixture.RawDds(40, 24));
        var catalog = CatalogLoader.Load(new(Folder: f.Dir("source")));
        var built = JobRunner.Build(catalog, Planner.Analyze(catalog, Capped(16)), Path.Combine(f.Root, "output"), Path.Combine(f.Root, "cache"), processor: new CpuMipProcessor());
        var info = Dds.Inspect(new MemoryStream(File.ReadAllBytes(Path.Combine(built.Output, "textures/a.dds")))).Info;
        Assert.Equal((false, 10, 6), (info.IsBlockCompressed, info.Width, info.Height));
    }
}

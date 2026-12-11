using OmniAudioTranslator.Core.Capture;

namespace OmniAudioTranslator.Core.Tests;

public class OverlayBoundsClamperTests
{
    private static readonly TargetRect Target = new(100, 200, 1100, 900);

    [Fact]
    public void ClampToTarget_InsideTarget_DoesNotMove()
    {
        (int x, int y) = OverlayBoundsClamper.ClampToTarget(300, 100, 200, 300, Target);

        Assert.Equal((200, 300), (x, y));
    }

    [Fact]
    public void ClampToTarget_LeftOfTarget_MovesToLeftEdge()
    {
        (int x, int y) = OverlayBoundsClamper.ClampToTarget(300, 100, 40, 300, Target);

        Assert.Equal((100, 300), (x, y));
    }

    [Fact]
    public void ClampToTarget_RightOfTarget_MovesToRightEdgeMinusWidth()
    {
        (int x, int y) = OverlayBoundsClamper.ClampToTarget(300, 100, 5000, 300, Target);

        Assert.Equal((800, 300), (x, y));
    }

    [Fact]
    public void ClampToTarget_BelowTarget_MovesToBottomEdgeMinusHeight()
    {
        (int x, int y) = OverlayBoundsClamper.ClampToTarget(300, 100, 200, 5000, Target);

        Assert.Equal((200, 800), (x, y));
    }

    [Fact]
    public void ClampToTarget_AboveTarget_MovesToTopEdge()
    {
        (int x, int y) = OverlayBoundsClamper.ClampToTarget(300, 100, 200, -500, Target);

        Assert.Equal((200, 200), (x, y));
    }

    [Fact]
    public void ClampToTarget_OverlayLargerThanTarget_AnchorsToTopLeft()
    {
        (int x, int y) = OverlayBoundsClamper.ClampToTarget(2000, 2000, 500, 500, Target);

        Assert.Equal((100, 200), (x, y));
    }

    [Fact]
    public void InitialPosition_PlacesBottomCenterWithinTarget()
    {
        (int x, int y) = OverlayBoundsClamper.InitialPosition(300, 100, Target, margin: 16);

        // 中央: 100 + (1000-300)/2 = 450
        // 下端から100+16上、さらに高さ700の10%(70)上: 900-100-16-70 = 714
        Assert.Equal((450, 714), (x, y));
    }

    [Fact]
    public void InitialPosition_IsRaisedTenPercentAboveBottomMargin()
    {
        (_, int y) = OverlayBoundsClamper.InitialPosition(300, 100, Target, margin: 16);

        int bottomMarginY = Target.Bottom - 100 - 16;
        Assert.Equal(bottomMarginY - Target.Height / 10, y);
    }

    [Fact]
    public void InitialPosition_TargetSmallerThanOverlay_StaysInside()
    {
        var small = new TargetRect(0, 0, 400, 300);

        (int x, int y) = OverlayBoundsClamper.InitialPosition(640, 160, small);

        Assert.Equal(0, x);
        Assert.True(y >= small.Top);
    }
}

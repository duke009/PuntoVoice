using PuntoVoice.Application;

namespace PuntoVoice.Tests;

public sealed class PushToTalkGestureTests
{
    [Fact]
    public void SpaceWithoutShift_PassesThrough()
    {
        var gesture = new PushToTalkGesture();

        HotkeyDecision decision = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: false, blockingModifierDown: false);

        Assert.Equal(HotkeyGestureAction.None, decision.Action);
        Assert.False(decision.Suppress);
        Assert.False(gesture.IsCapturing);
    }

    [Fact]
    public void ShiftSpace_StartsCapture_AndReleasingSpaceStops()
    {
        var gesture = new PushToTalkGesture();

        HotkeyDecision start = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);
        Assert.Equal(HotkeyGestureAction.Start, start.Action);
        Assert.True(start.Suppress);
        Assert.True(gesture.IsCapturing);

        HotkeyDecision stop = gesture.OnKeyUp(PushToTalkGesture.VkSpace);
        Assert.Equal(HotkeyGestureAction.Stop, stop.Action);
        Assert.True(stop.Suppress);
        Assert.False(gesture.IsCapturing);
    }

    [Fact]
    public void AutoRepeatSpace_IsSwallowed_AndDoesNotRestart()
    {
        var gesture = new PushToTalkGesture();
        gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);

        HotkeyDecision repeat = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);

        Assert.Equal(HotkeyGestureAction.None, repeat.Action);
        Assert.True(repeat.Suppress);
        Assert.True(gesture.IsCapturing);
    }

    [Fact]
    public void ReleasingShiftBeforeSpace_Stops_AndSwallowsRemainingSpaceEvents()
    {
        var gesture = new PushToTalkGesture();
        gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);

        HotkeyDecision stop = gesture.OnKeyUp(PushToTalkGesture.VkLShift);
        Assert.Equal(HotkeyGestureAction.Stop, stop.Action);
        Assert.False(stop.Suppress);
        Assert.False(gesture.IsCapturing);

        HotkeyDecision autoRepeat = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: false, blockingModifierDown: false);
        Assert.Equal(HotkeyGestureAction.None, autoRepeat.Action);
        Assert.True(autoRepeat.Suppress);

        HotkeyDecision spaceUp = gesture.OnKeyUp(PushToTalkGesture.VkSpace);
        Assert.Equal(HotkeyGestureAction.None, spaceUp.Action);
        Assert.True(spaceUp.Suppress);

        HotkeyDecision nextSpace = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: false, blockingModifierDown: false);
        Assert.False(nextSpace.Suppress);
    }

    [Fact]
    public void BlockingModifier_PreventsStart()
    {
        var gesture = new PushToTalkGesture();

        HotkeyDecision decision = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: true);

        Assert.Equal(HotkeyGestureAction.None, decision.Action);
        Assert.False(decision.Suppress);
        Assert.False(gesture.IsCapturing);

        HotkeyDecision spaceUp = gesture.OnKeyUp(PushToTalkGesture.VkSpace);
        Assert.False(spaceUp.Suppress);
    }

    [Fact]
    public void SpaceHeldBeforeShift_DoesNotStartOnAutoRepeat()
    {
        var gesture = new PushToTalkGesture();

        HotkeyDecision spaceDown = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: false, blockingModifierDown: false);
        HotkeyDecision shiftDown = gesture.OnKeyDown(PushToTalkGesture.VkShift, shiftDown: false, blockingModifierDown: false);
        HotkeyDecision repeatWithShift = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);
        HotkeyDecision spaceUp = gesture.OnKeyUp(PushToTalkGesture.VkSpace);

        Assert.False(spaceDown.Suppress);
        Assert.False(shiftDown.Suppress);
        Assert.False(repeatWithShift.Suppress);
        Assert.Equal(HotkeyGestureAction.None, repeatWithShift.Action);
        Assert.False(spaceUp.Suppress);
        Assert.False(gesture.IsCapturing);
    }

    [Fact]
    public void RightShift_AlsoStarts_AndShiftReleaseStops()
    {
        var gesture = new PushToTalkGesture();

        HotkeyDecision start = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);
        HotkeyDecision stop = gesture.OnKeyUp(PushToTalkGesture.VkRShift);

        Assert.Equal(HotkeyGestureAction.Start, start.Action);
        Assert.Equal(HotkeyGestureAction.Stop, stop.Action);
        Assert.False(stop.Suppress);
        Assert.False(gesture.IsCapturing);
    }

    [Fact]
    public void SecondChord_WorksAfterPreviousRelease()
    {
        var gesture = new PushToTalkGesture();
        gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);
        gesture.OnKeyUp(PushToTalkGesture.VkSpace);

        HotkeyDecision secondStart = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);

        Assert.Equal(HotkeyGestureAction.Start, secondStart.Action);
        Assert.True(secondStart.Suppress);
    }

    [Fact]
    public void Reset_ClearsActiveCapture()
    {
        var gesture = new PushToTalkGesture();
        gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: true, blockingModifierDown: false);

        gesture.Reset();

        Assert.False(gesture.IsCapturing);
        HotkeyDecision next = gesture.OnKeyDown(PushToTalkGesture.VkSpace, shiftDown: false, blockingModifierDown: false);
        Assert.False(next.Suppress);
    }

    [Fact]
    public void StraySpaceUp_AndShiftUp_PassThrough()
    {
        var gesture = new PushToTalkGesture();

        Assert.False(gesture.OnKeyUp(PushToTalkGesture.VkSpace).Suppress);
        Assert.False(gesture.OnKeyUp(PushToTalkGesture.VkShift).Suppress);
    }
}

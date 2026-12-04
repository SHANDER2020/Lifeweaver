using Lifeweaver.Core;

namespace Lifeweaver.Tests;

public class HotkeyStateMachineTests
{
    const int LWin = 0x5B, RWin = 0x5C, LShift = 0xA0, RShift = 0xA1, LCtrl = 0xA2, LMenu = 0xA4, S = 0x53;
    const bool Down = true, Up = false, Real = false, Injected = true;

    static readonly HookDecision Pass = new(HookAction.PassThrough, Trigger: false, InjectDummyFirst: false);
    static readonly HookDecision SwallowTrigger = new(HookAction.Swallow, Trigger: true, InjectDummyFirst: false);
    static readonly HookDecision SwallowOnly = new(HookAction.Swallow, Trigger: false, InjectDummyFirst: false);
    static readonly HookDecision PassInject = new(HookAction.PassThrough, Trigger: false, InjectDummyFirst: true);

    static HookDecision[] Seq(HotkeyStateMachine sm, params (int vk, bool down, bool injected)[] ev)
        => ev.Select(e => sm.OnKey(e.vk, e.down, e.injected)).ToArray();

    static HookDecision[] Seq(params (int vk, bool down, bool injected)[] ev) => Seq(new HotkeyStateMachine(), ev);

    [Fact]
    public void WinShiftS_Triggers_AndSwallowsS()
    {
        var d = Seq((LWin, Down, Real), (LShift, Down, Real), (S, Down, Real), (S, Up, Real), (LShift, Up, Real), (LWin, Up, Real));
        Assert.Equal(new[] { Pass, Pass, SwallowTrigger, SwallowOnly, Pass, PassInject }, d);
    }

    [Fact]
    public void ShiftThenWin_Triggers()
    {
        var d = Seq((LShift, Down, Real), (LWin, Down, Real), (S, Down, Real));
        Assert.Equal(new[] { Pass, Pass, SwallowTrigger }, d);
    }

    [Fact]
    public void RightKeys_Trigger()
    {
        var d = Seq((RWin, Down, Real), (RShift, Down, Real), (S, Down, Real), (S, Up, Real), (RShift, Up, Real), (RWin, Up, Real));
        Assert.Equal(new[] { Pass, Pass, SwallowTrigger, SwallowOnly, Pass, PassInject }, d);
    }

    [Fact]
    public void WinS_WithoutShift_PassesThrough()
    {
        var d = Seq((LWin, Down, Real), (S, Down, Real), (S, Up, Real), (LWin, Up, Real));
        Assert.All(d, x => Assert.Equal(Pass, x));
    }

    [Fact]
    public void CtrlShiftWinS_PassesThrough()
    {
        var d = Seq((LCtrl, Down, Real), (LShift, Down, Real), (LWin, Down, Real), (S, Down, Real), (S, Up, Real), (LWin, Up, Real));
        Assert.All(d, x => Assert.Equal(Pass, x));
    }

    [Fact]
    public void AltShiftWinS_PassesThrough()
    {
        var d = Seq((LMenu, Down, Real), (LShift, Down, Real), (LWin, Down, Real), (S, Down, Real), (S, Up, Real), (LWin, Up, Real));
        Assert.All(d, x => Assert.Equal(Pass, x));
    }

    [Fact]
    public void AutoRepeat_TriggersOnce()
    {
        var d = Seq((LWin, Down, Real), (LShift, Down, Real), (S, Down, Real), (S, Down, Real), (S, Down, Real));
        Assert.Equal(new[] { SwallowTrigger, SwallowOnly, SwallowOnly }, d[2..]);
        Assert.Single(d, x => x.Trigger);
    }

    [Fact]
    public void InjectedEvents_Ignored()
    {
        var d = Seq((LWin, Down, Injected), (LShift, Down, Injected), (S, Down, Real));
        Assert.All(d, x => Assert.Equal(Pass, x));
    }

    [Fact]
    public void InjectedEvents_DoNotDisturbActiveCombo()
    {
        var d = Seq((LWin, Down, Real), (LShift, Down, Real), (0xFF, Down, Injected), (LWin, Up, Injected), (S, Down, Real));
        Assert.Equal(SwallowTrigger, d[^1]);
    }

    [Fact]
    public void SecondComboAfterRelease_TriggersAgain()
    {
        var sm = new HotkeyStateMachine();
        var combo = new (int, bool, bool)[] { (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real), (S, Up, Real), (LShift, Up, Real), (LWin, Up, Real) };
        var first = Seq(sm, combo);
        var second = Seq(sm, combo);
        Assert.Equal(first, second);
        Assert.Equal(SwallowTrigger, second[2]);
        Assert.Equal(PassInject, second[5]);
    }

    [Fact]
    public void WinUpAfterPlainWinS_DoesNotInject_AfterEarlierCombo()
    {
        var sm = new HotkeyStateMachine();
        Seq(sm, (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real), (S, Up, Real), (LShift, Up, Real), (LWin, Up, Real));
        var d = Seq(sm, (LWin, Down, Real), (S, Down, Real), (S, Up, Real), (LWin, Up, Real));
        Assert.All(d, x => Assert.Equal(Pass, x));
    }

    [Fact]
    public void Reset_ClearsTrackedModifiers()
    {
        var sm = new HotkeyStateMachine();
        Seq(sm, (LWin, Down, Real), (LShift, Down, Real));
        sm.Reset();
        Assert.Equal(Pass, sm.OnKey(S, true, false));
    }

    [Fact]
    public void StuckWin_NotPhysicallyDown_CorrectsStateAndPassesThrough()
    {
        // Win+L locks the session; the Win-up is never seen, so Win stays "down" in the tracked state.
        var physicallyDown = new HashSet<int> { LShift };
        var sm = new HotkeyStateMachine(physicallyDown.Contains);
        var d = Seq(sm, (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real), (S, Up, Real));
        Assert.Equal(new[] { Pass, Pass, Pass, Pass }, d);

        // State was corrected: a later real combo still works once Win is really down.
        physicallyDown.Add(LWin);
        var again = Seq(sm, (LWin, Down, Real), (S, Down, Real));
        Assert.Equal(SwallowTrigger, again[1]);
    }

    [Fact]
    public void StuckCtrl_NotPhysicallyDown_StillTriggers()
    {
        var physicallyDown = new HashSet<int> { LWin, LShift };
        var sm = new HotkeyStateMachine(physicallyDown.Contains);
        // Ctrl-up was missed (e.g. hook dropped / session switch); tracked Ctrl is stale.
        var d = Seq(sm, (LCtrl, Down, Real), (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real));
        Assert.Equal(SwallowTrigger, d[^1]);
    }

    [Fact]
    public void Ctrl_PhysicallyDown_StillBlocks()
    {
        var sm = new HotkeyStateMachine(new HashSet<int> { LWin, LShift, LCtrl }.Contains);
        var d = Seq(sm, (LCtrl, Down, Real), (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real));
        Assert.Equal(Pass, d[^1]);
    }

    [Fact]
    public void AutoRepeat_WithProvider_TriggersOnce()
    {
        // A swallowed S never reaches the async key state, so the provider reports S as up while it is held.
        // Repeats must still be recognised as repeats, not new presses.
        var sm = new HotkeyStateMachine(new HashSet<int> { LWin, LShift }.Contains);
        var d = Seq(sm, (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real), (S, Down, Real), (S, Down, Real));
        Assert.Equal(new[] { SwallowTrigger, SwallowOnly, SwallowOnly }, d[2..]);
    }

    [Fact]
    public void Reset_ClearsSwallowedS_AndComboUsed()
    {
        var sm = new HotkeyStateMachine();
        Seq(sm, (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real));
        sm.Reset();
        // S-up of the old press is no longer ours, and Win-up no longer injects.
        var d = Seq(sm, (S, Up, Real), (LWin, Up, Real));
        Assert.Equal(new[] { Pass, Pass }, d);
        // A fresh combo after Reset triggers (not treated as auto-repeat).
        Assert.Equal(SwallowTrigger, Seq(sm, (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real))[2]);
    }

    [Fact]
    public void PhysicalCheck_Confirmed_Triggers()
    {
        var sm = new HotkeyStateMachine(vk => vk is LWin or LShift or 0x10);
        var d = Seq(sm, (LWin, Down, Real), (LShift, Down, Real), (S, Down, Real));
        Assert.Equal(SwallowTrigger, d[2]);
    }
}

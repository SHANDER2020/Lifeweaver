namespace Lifeweaver.Core;

/// <summary>What the low-level keyboard hook should do with the current key event.</summary>
public enum HookAction { PassThrough, Swallow }

/// <param name="Action">Pass the event on or swallow it.</param>
/// <param name="Trigger">Start a capture (first S-down of a Shift+Win+S combo only).</param>
/// <param name="InjectDummyFirst">Inject a dummy key before letting this Win-up through, so Start does not open.</param>
public readonly record struct HookDecision(HookAction Action, bool Trigger, bool InjectDummyFirst);

/// <summary>
/// Pure decision logic for the Shift+Win+S hotkey, fed one low-level keyboard event at a time.
/// Not thread-safe: call only from the hook thread.
/// </summary>
public sealed class HotkeyStateMachine
{
    const int VkLWin = 0x5B, VkRWin = 0x5C;
    const int VkShift = 0x10, VkLShift = 0xA0, VkRShift = 0xA1;
    const int VkLCtrl = 0xA2, VkRCtrl = 0xA3, VkLMenu = 0xA4, VkRMenu = 0xA5;
    const int VkS = 0x53;

    static readonly HookDecision Pass = new(HookAction.PassThrough, false, false);

    readonly Func<int, bool>? _isPhysicallyDown;

    bool _lWin, _rWin, _shift, _lShift, _rShift, _lCtrl, _rCtrl, _lMenu, _rMenu;
    bool _sSwallowed;  // the current S press is ours: swallow its repeats and its key-up
    bool _comboUsed;   // a combo fired while Win is held: the Win-up must not open Start

    /// <param name="isPhysicallyDown">
    /// Optional check of the real key state (e.g. <c>GetAsyncKeyState</c>), consulted at S-down before
    /// triggering. Corrects tracked modifiers that got stuck because their key-up was never seen
    /// (Win+L locks the session before the Win-up). Null trusts the tracked state.
    /// </param>
    public HotkeyStateMachine(Func<int, bool>? isPhysicallyDown = null) => _isPhysicallyDown = isPhysicallyDown;

    bool Win => _lWin || _rWin;
    bool Shift => _shift || _lShift || _rShift;
    bool Ctrl => _lCtrl || _rCtrl;
    bool Alt => _lMenu || _rMenu;

    public HookDecision OnKey(int vk, bool down, bool injected)
    {
        if (injected) return Pass;

        switch (vk)
        {
            case VkLWin: case VkRWin:
                if (vk == VkLWin) _lWin = down; else _rWin = down;
                if (!down && _comboUsed)
                {
                    _comboUsed = false;
                    return new(HookAction.PassThrough, false, InjectDummyFirst: true);
                }
                return Pass;
            case VkShift: _shift = down; return Pass;
            case VkLShift: _lShift = down; return Pass;
            case VkRShift: _rShift = down; return Pass;
            case VkLCtrl: _lCtrl = down; return Pass;
            case VkRCtrl: _rCtrl = down; return Pass;
            case VkLMenu: _lMenu = down; return Pass;
            case VkRMenu: _rMenu = down; return Pass;
            case VkS:
                return down ? OnSDown() : OnSUp();
            default:
                return Pass;
        }
    }

    HookDecision OnSDown()
    {
        // Auto-repeat of our S. Deliberately not re-checked with isPhysicallyDown(S): a key swallowed by an
        // LL hook never reaches the async key state, so GetAsyncKeyState(S) reads "up" on every repeat.
        // If an S-up is ever missed, the next S press is swallowed without a trigger and its S-up clears this.
        if (_sSwallowed) return new(HookAction.Swallow, false, false);
        if (!(Win && Shift)) return Pass;
        if ((Ctrl || Alt) && !ClearStaleCtrlAlt()) return Pass;
        if (!ModifiersReallyDown()) return Pass;

        _sSwallowed = true;
        _comboUsed = true;
        return new(HookAction.Swallow, Trigger: true, false);
    }

    HookDecision OnSUp()
    {
        if (!_sSwallowed) return Pass;
        _sSwallowed = false;
        return new(HookAction.Swallow, false, false);
    }

    /// <summary>Drops tracked Ctrl/Alt flags whose key is not really down. True if no Ctrl/Alt remains.</summary>
    bool ClearStaleCtrlAlt()
    {
        if (_isPhysicallyDown is null) return false;
        if (_lCtrl && !_isPhysicallyDown(VkLCtrl)) _lCtrl = false;
        if (_rCtrl && !_isPhysicallyDown(VkRCtrl)) _rCtrl = false;
        if (_lMenu && !_isPhysicallyDown(VkLMenu)) _lMenu = false;
        if (_rMenu && !_isPhysicallyDown(VkRMenu)) _rMenu = false;
        return !Ctrl && !Alt;
    }

    bool ModifiersReallyDown()
    {
        if (_isPhysicallyDown is null) return true;
        bool winOk = _isPhysicallyDown(VkLWin) || _isPhysicallyDown(VkRWin);
        bool shiftOk = _isPhysicallyDown(VkLShift) || _isPhysicallyDown(VkRShift) || _isPhysicallyDown(VkShift);
        if (!winOk) _lWin = _rWin = false;
        if (!shiftOk) _shift = _lShift = _rShift = false;
        return winOk && shiftOk;
    }

    /// <summary>Forget all tracked key state (after session unlock / resume, when key-ups may have been missed).</summary>
    public void Reset()
    {
        _lWin = _rWin = _shift = _lShift = _rShift = _lCtrl = _rCtrl = _lMenu = _rMenu = false;
        _sSwallowed = _comboUsed = false;
    }
}

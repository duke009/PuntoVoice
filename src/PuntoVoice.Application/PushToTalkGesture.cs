namespace PuntoVoice.Application;

public enum HotkeyGestureAction
{
    None = 0,
    Start = 1,
    Stop = 2
}

public readonly record struct HotkeyDecision(HotkeyGestureAction Action, bool Suppress)
{
    public static HotkeyDecision PassThrough => new(HotkeyGestureAction.None, false);

    public static HotkeyDecision SuppressOnly => new(HotkeyGestureAction.None, true);
}

/// <summary>
/// Чистая логика жеста «удерживать Shift+Space». Не зависит от Win32 и легко тестируется.
/// </summary>
public sealed class PushToTalkGesture
{
    public const int VkSpace = 0x20;
    public const int VkShift = 0x10;
    public const int VkLShift = 0xA0;
    public const int VkRShift = 0xA1;

    private bool _capturing;
    private bool _swallowSpace;
    private bool _spaceDown;

    public bool IsCapturing => _capturing;

    public HotkeyDecision OnKeyDown(int virtualKey, bool shiftDown, bool blockingModifierDown)
    {
        if (virtualKey != VkSpace)
        {
            return HotkeyDecision.PassThrough;
        }

        if (_swallowSpace)
        {
            // Авто-повтор пробела, который уже превращён в запись.
            return HotkeyDecision.SuppressOnly;
        }

        if (_spaceDown)
        {
            // Авто-повтор обычного пробела, нажатого без Shift.
            return HotkeyDecision.PassThrough;
        }

        _spaceDown = true;

        if (!_capturing && shiftDown && !blockingModifierDown)
        {
            _capturing = true;
            _swallowSpace = true;
            return new HotkeyDecision(HotkeyGestureAction.Start, true);
        }

        return HotkeyDecision.PassThrough;
    }

    public HotkeyDecision OnKeyUp(int virtualKey)
    {
        if (virtualKey == VkSpace)
        {
            _spaceDown = false;

            if (!_swallowSpace)
            {
                return HotkeyDecision.PassThrough;
            }

            _swallowSpace = false;
            if (_capturing)
            {
                _capturing = false;
                return new HotkeyDecision(HotkeyGestureAction.Stop, true);
            }

            // Пробел был зажат дольше Shift: отпускание всё равно глотаем,
            // иначе в поле ввода улетит лишний пробел.
            return HotkeyDecision.SuppressOnly;
        }

        if (IsShiftKey(virtualKey) && _capturing)
        {
            _capturing = false;
            return new HotkeyDecision(HotkeyGestureAction.Stop, false);
        }

        return HotkeyDecision.PassThrough;
    }

    public void Reset()
    {
        _capturing = false;
        _swallowSpace = false;
        _spaceDown = false;
    }

    public static bool IsShiftKey(int virtualKey) =>
        virtualKey is VkShift or VkLShift or VkRShift;
}

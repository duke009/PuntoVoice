using System.Diagnostics;
using System.Runtime.InteropServices;
using PuntoVoice.Application;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.Infrastructure.Input;

/// <summary>
/// Глобальный низкоуровневый клавиатурный хук для Shift+Space. Работает в отдельном потоке
/// с собственным циклом сообщений, чтобы не зависеть от UI-потока.
/// </summary>
public sealed class PushToTalkHotkeySource : IHotkeySource
{
    private const double QuickTapThresholdMs = 250d;
    private static readonly UIntPtr SpaceReplaySignature = (UIntPtr)0x50564F49;
    private static readonly int InputStructSize = Marshal.SizeOf<NativeMethods.INPUT>();

    private readonly IKeyboardLayoutProvider _layoutProvider;
    private readonly IAppLogger _logger;
    private readonly PushToTalkGesture _gesture = new();
    private readonly ManualResetEventSlim _started = new(false);
    private readonly object _sync = new();

    private Thread? _thread;
    private NativeMethods.LowLevelKeyboardProc? _hookProc;
    private uint _threadId;
    private IntPtr _hookHandle;
    private int _hookError;
    private long _captureStartedAt;
    private bool _controlDuringCapture;
    private volatile bool _running;
    private int _disposed;

    public PushToTalkHotkeySource(IKeyboardLayoutProvider layoutProvider, IAppLogger logger)
    {
        _layoutProvider = layoutProvider ?? throw new ArgumentNullException(nameof(layoutProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public event EventHandler<HotkeyPressedEventArgs>? Pressed;

    public event EventHandler<HotkeyReleasedEventArgs>? Released;

    public event EventHandler? Canceled;

    public event EventHandler<HotkeySkipAiChangedEventArgs>? SkipAiChanged;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        lock (_sync)
        {
            if (_thread is not null)
            {
                throw new InvalidOperationException("Источник хоткея уже запущен.");
            }

            _running = true;
            _gesture.Reset();
            _thread = new Thread(HookThreadProc)
            {
                IsBackground = true,
                Name = "PuntoVoice.KeyboardHook"
            };
            _thread.Start();
        }

        if (!_started.Wait(TimeSpan.FromSeconds(5)))
        {
            throw new InvalidOperationException("Не удалось запустить поток клавиатурного хука.");
        }

        if (_hookHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                $"Не удалось установить глобальный хук клавиатуры (Win32 error {_hookError}).");
        }

        _logger.Info("Глобальный хоткей Shift+Space активен.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _running = false;
        uint threadId = _threadId;
        if (threadId != 0)
        {
            NativeMethods.PostThreadMessage(threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        Thread? thread = _thread;
        if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        _started.Dispose();
    }

    private void HookThreadProc()
    {
        _threadId = NativeMethods.GetCurrentThreadId();
        _hookProc = HookCallback;
        _hookHandle = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL,
            _hookProc,
            NativeMethods.GetModuleHandle(null),
            0);

        if (_hookHandle == IntPtr.Zero)
        {
            _hookError = Marshal.GetLastWin32Error();
            _started.Set();
            return;
        }

        _started.Set();

        try
        {
            while (_running)
            {
                int result = NativeMethods.GetMessage(out NativeMethods.MSG message, IntPtr.Zero, 0, 0);
                if (result <= 0)
                {
                    break;
                }

                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessage(ref message);
            }
        }
        finally
        {
            if (_hookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                int message = wParam.ToInt32();
                bool isDown = message is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
                bool isUp = message is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    NativeMethods.KBDLLHOOKSTRUCT data =
                        Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

                    // Синтетические события внешних программ и экранных клавиатур обрабатываем,
                    // а собственный продублированный пробел для короткого нажатия — пропускаем.
                    if (data.dwExtraInfo != SpaceReplaySignature)
                    {
                        bool isControlKey = data.vkCode is NativeMethods.VK_CONTROL
                            or NativeMethods.VK_LCONTROL
                            or NativeMethods.VK_RCONTROL;
                        if (isDown && isControlKey && _gesture.IsCapturing && !_controlDuringCapture)
                        {
                            _controlDuringCapture = true;
                            RaiseSkipAiChanged(true);
                        }

                        HotkeyDecision decision;
                        if (isDown)
                        {
                            bool shiftDown = NativeMethods.IsKeyDown(NativeMethods.VK_LSHIFT)
                                || NativeMethods.IsKeyDown(NativeMethods.VK_RSHIFT)
                                || NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT);

                            bool blockingModifierDown = NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL)
                                || NativeMethods.IsKeyDown(NativeMethods.VK_MENU)
                                || NativeMethods.IsKeyDown(NativeMethods.VK_LWIN)
                                || NativeMethods.IsKeyDown(NativeMethods.VK_RWIN);

                            decision = _gesture.OnKeyDown((int)data.vkCode, shiftDown, blockingModifierDown);
                        }
                        else
                        {
                            decision = _gesture.OnKeyUp((int)data.vkCode);
                        }

                        if (decision.Action == HotkeyGestureAction.Start)
                        {
                            _captureStartedAt = Stopwatch.GetTimestamp();
                            _controlDuringCapture = false;
                            InputLanguage language = _layoutProvider.GetForegroundLanguage();
                            RaisePressed(language);
                        }
                        else if (decision.Action == HotkeyGestureAction.Stop)
                        {
                            double heldMs = Stopwatch.GetElapsedTime(_captureStartedAt).TotalMilliseconds;
                            if (heldMs < QuickTapThresholdMs)
                            {
                                _controlDuringCapture = false;
                                // Короткий Shift+Space — это обычный пробел, а не голосовой ввод.
                                RaiseCanceled();
                                ScheduleSpaceReplay();
                                _logger.Info($"Короткое нажатие Shift+Space ({heldMs:F0} мс) — вставлен пробел.");
                            }
                            else
                            {
                                bool skipTextPostProcessing = _controlDuringCapture || IsControlDown();
                                _controlDuringCapture = false;
                                RaiseReleased(skipTextPostProcessing);
                            }
                        }

                        if (decision.Suppress)
                        {
                            return (IntPtr)1;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка в обработчике глобального хоткея.", ex);
        }

        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private void ScheduleSpaceReplay()
    {
        ThreadPool.QueueUserWorkItem(static state => ((PushToTalkHotkeySource)state!).ReplaySpace(), this);
    }

    private void ReplaySpace()
    {
        try
        {
            Thread.Sleep(15);
            var extraInfo = (IntPtr)(long)SpaceReplaySignature.ToUInt64();
            NativeMethods.INPUT[] inputs =
            {
                NativeMethods.CreateKeyInput(NativeMethods.VK_SPACE, NativeMethods.SCAN_SPACE, 0, extraInfo),
                NativeMethods.CreateKeyInput(
                    NativeMethods.VK_SPACE,
                    NativeMethods.SCAN_SPACE,
                    NativeMethods.KEYEVENTF_KEYUP,
                    extraInfo)
            };

            uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, InputStructSize);
            if (sent != (uint)inputs.Length)
            {
                _logger.Warn(
                    $"Не удалось продублировать пробел для короткого Shift+Space (Win32 error {Marshal.GetLastWin32Error()}).");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Ошибка дублирования пробела для короткого Shift+Space.", ex);
        }
    }

    private void RaisePressed(InputLanguage language)
    {
        EventHandler<HotkeyPressedEventArgs>? handler = Pressed;
        if (handler is null)
        {
            return;
        }

        var args = new HotkeyPressedEventArgs(language);
        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<HotkeyPressedEventArgs>)subscriber)(this, args);
            }
            catch (Exception ex)
            {
                _logger.Error("Обработчик нажатия хоткея завершился с ошибкой.", ex);
            }
        }
    }

    private static bool IsControlDown() =>
        NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL)
        || NativeMethods.IsKeyDown(NativeMethods.VK_LCONTROL)
        || NativeMethods.IsKeyDown(NativeMethods.VK_RCONTROL);

    private void RaiseReleased(bool skipTextPostProcessing)
    {
        EventHandler<HotkeyReleasedEventArgs>? handler = Released;
        if (handler is null)
        {
            return;
        }

        var args = new HotkeyReleasedEventArgs(skipTextPostProcessing);
        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<HotkeyReleasedEventArgs>)subscriber)(this, args);
            }
            catch (Exception ex)
            {
                _logger.Error("Обработчик события отпускания клавиш завершился с ошибкой.", ex);
            }
        }
    }

    private void RaiseCanceled()
    {
        InvokeSimpleEvent(Canceled, "Обработчик события отмены записи завершился с ошибкой.");
    }

    private void RaiseSkipAiChanged(bool skipTextPostProcessing)
    {
        EventHandler<HotkeySkipAiChangedEventArgs>? handler = SkipAiChanged;
        if (handler is null)
        {
            return;
        }

        var args = new HotkeySkipAiChangedEventArgs(skipTextPostProcessing);
        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<HotkeySkipAiChangedEventArgs>)subscriber)(this, args);
            }
            catch (Exception ex)
            {
                _logger.Error("Обработчик события Ctrl во время записи завершился с ошибкой.", ex);
            }
        }
    }

    private void InvokeSimpleEvent(EventHandler? handler, string errorMessage)
    {
        if (handler is null)
        {
            return;
        }

        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler)subscriber)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.Error(errorMessage, ex);
            }
        }
    }
}

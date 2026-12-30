using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;

namespace PuntoVoice.Infrastructure.Input;

public sealed class WindowsTextInjector : ITextInjector
{
    private const int InputsPerBatch = 64;
    private static readonly int InputStructSize = Marshal.SizeOf<NativeMethods.INPUT>();

    private readonly IAppLogger _logger;

    public WindowsTextInjector(IAppLogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task InjectAsync(string text, InjectionMode mode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Task.CompletedTask;
        }

        cancellationToken.ThrowIfCancellationRequested();

        return mode == InjectionMode.ClipboardPaste
            ? InjectViaClipboardAsync(text, cancellationToken)
            : InjectViaUnicodeAsync(text, cancellationToken);
    }

    public async Task PressEnterAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Delay(25, cancellationToken).ConfigureAwait(false);

        var inputs = new List<NativeMethods.INPUT>(2);
        AppendEnter(inputs);
        FlushInputs(inputs);

        await Task.Delay(15, cancellationToken).ConfigureAwait(false);
    }

    private static async Task InjectViaUnicodeAsync(string text, CancellationToken cancellationToken)
    {
        var inputs = new List<NativeMethods.INPUT>(InputsPerBatch + 4);

        for (int index = 0; index < text.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            char character = text[index];

            if (character == '\r')
            {
                if (index + 1 < text.Length && text[index + 1] == '\n')
                {
                    continue;
                }

                AppendEnter(inputs);
            }
            else if (character == '\n')
            {
                AppendEnter(inputs);
            }
            else
            {
                inputs.Add(NativeMethods.CreateKeyInput(0, character, NativeMethods.KEYEVENTF_UNICODE));
                inputs.Add(NativeMethods.CreateKeyInput(
                    0,
                    character,
                    NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP));
            }

            if (inputs.Count >= InputsPerBatch)
            {
                FlushInputs(inputs);
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            }
        }

        if (inputs.Count > 0)
        {
            FlushInputs(inputs);
        }

        await Task.Delay(25, cancellationToken).ConfigureAwait(false);
    }

    private async Task InjectViaClipboardAsync(string text, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                ClipboardSnapshot snapshot = CaptureClipboard();
                try
                {
                    SetClipboardText(text);
                    SendCtrlV();
                    Thread.Sleep(200);
                }
                finally
                {
                    RestoreClipboard(snapshot);
                }

                completion.TrySetResult();
            }
            catch (OperationCanceledException ex)
            {
                completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "PuntoVoice.ClipboardInjector"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        await completion.Task.ConfigureAwait(false);
    }

    private static void AppendEnter(List<NativeMethods.INPUT> inputs)
    {
        inputs.Add(NativeMethods.CreateKeyInput(
            NativeMethods.VK_RETURN,
            NativeMethods.SCAN_RETURN,
            0));
        inputs.Add(NativeMethods.CreateKeyInput(
            NativeMethods.VK_RETURN,
            NativeMethods.SCAN_RETURN,
            NativeMethods.KEYEVENTF_KEYUP));
    }

    private static void FlushInputs(List<NativeMethods.INPUT> inputs)
    {
        NativeMethods.INPUT[] array = inputs.ToArray();
        inputs.Clear();

        uint sent = NativeMethods.SendInput((uint)array.Length, array, InputStructSize);
        if (sent != (uint)array.Length)
        {
            int errorCode = Marshal.GetLastWin32Error();
            throw new TextInjectionException(
                "Windows не приняла программный ввод текста. Если целевое приложение запущено от имени администратора, запустите PuntoVoice тоже от администратора.",
                new Win32Exception(errorCode));
        }
    }

    private static void SendCtrlV()
    {
        NativeMethods.INPUT[] inputs =
        {
            NativeMethods.CreateKeyInput(NativeMethods.VK_CONTROL_USHORT, 0, 0),
            NativeMethods.CreateKeyInput(NativeMethods.VK_V_USHORT, 0, 0),
            NativeMethods.CreateKeyInput(NativeMethods.VK_V_USHORT, 0, NativeMethods.KEYEVENTF_KEYUP),
            NativeMethods.CreateKeyInput(NativeMethods.VK_CONTROL_USHORT, 0, NativeMethods.KEYEVENTF_KEYUP)
        };

        uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, InputStructSize);
        if (sent != (uint)inputs.Length)
        {
            int errorCode = Marshal.GetLastWin32Error();
            throw new TextInjectionException(
                "Windows не приняла команду вставки Ctrl+V. Если целевое приложение запущено от имени администратора, запустите PuntoVoice тоже от администратора.",
                new Win32Exception(errorCode));
        }
    }

    private static void SetClipboardText(string text)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text, TextDataFormat.UnicodeText);
                return;
            }
            catch (ExternalException) when (attempt < 2)
            {
                Thread.Sleep(40);
            }
        }
    }

    private ClipboardSnapshot CaptureClipboard()
    {
        var snapshot = new ClipboardSnapshot();

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                IDataObject? data = Clipboard.GetDataObject();
                if (data is null)
                {
                    return snapshot;
                }

                foreach (string format in data.GetFormats(autoConvert: false))
                {
                    try
                    {
                        object? value = data.GetData(format, autoConvert: false);
                        switch (value)
                        {
                            case string text:
                                snapshot.Items.Add(new KeyValuePair<string, object>(format, text));
                                break;
                            case string[] files:
                                snapshot.Items.Add(new KeyValuePair<string, object>(format, files.ToArray()));
                                break;
                            case byte[] bytes:
                                snapshot.Items.Add(new KeyValuePair<string, object>(format, bytes.ToArray()));
                                break;
                            case MemoryStream stream:
                                snapshot.Items.Add(new KeyValuePair<string, object>(format, new MemoryStream(stream.ToArray())));
                                break;
                            case Bitmap bitmap:
                                snapshot.Items.Add(new KeyValuePair<string, object>(format, new Bitmap(bitmap)));
                                break;
                        }
                    }
                    catch
                    {
                    }
                }

                return snapshot;
            }
            catch (ExternalException) when (attempt < 2)
            {
                Thread.Sleep(40);
            }
            catch (Exception ex)
            {
                _logger.Warn("Не удалось сохранить содержимое буфера обмена.", ex);
                return snapshot;
            }
        }
    }

    private void RestoreClipboard(ClipboardSnapshot snapshot)
    {
        if (snapshot.Items.Count == 0)
        {
            return;
        }

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var data = new DataObject();
                foreach (KeyValuePair<string, object> item in snapshot.Items)
                {
                    try
                    {
                        data.SetData(item.Key, autoConvert: false, item.Value);
                    }
                    catch
                    {
                    }
                }

                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            catch (ExternalException) when (attempt < 2)
            {
                Thread.Sleep(40);
            }
            catch (Exception ex)
            {
                _logger.Warn("Не удалось восстановить содержимое буфера обмена.", ex);
                return;
            }
        }
    }

    private sealed class ClipboardSnapshot
    {
        public List<KeyValuePair<string, object>> Items { get; } = new();
    }
}

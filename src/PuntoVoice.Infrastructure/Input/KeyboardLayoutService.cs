using System.Globalization;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.Infrastructure.Input;

public sealed class KeyboardLayoutService : IKeyboardLayoutProvider
{
    public InputLanguage GetForegroundLanguage()
    {
        InputLanguage fallback = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("ru", StringComparison.OrdinalIgnoreCase)
            ? InputLanguage.Russian
            : InputLanguage.English;

        try
        {
            IntPtr foregroundWindow = NativeMethods.GetForegroundWindow();
            uint threadId = foregroundWindow != IntPtr.Zero
                ? NativeMethods.GetWindowThreadProcessId(foregroundWindow, out _)
                : 0;

            IntPtr layout = threadId != 0
                ? NativeMethods.GetKeyboardLayout(threadId)
                : NativeMethods.GetKeyboardLayout(0);

            if (layout == IntPtr.Zero)
            {
                return fallback;
            }

            int langId = (int)((long)layout & 0xFFFF);
            return InputLanguageExtensions.TryFromLangId(langId, out InputLanguage language)
                ? language
                : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}

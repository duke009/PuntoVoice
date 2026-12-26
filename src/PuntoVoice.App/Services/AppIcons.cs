using System.Drawing;

namespace PuntoVoice.App.Services;

internal static class AppIcons
{
    public static Icon Load()
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "PuntoVoice.ico");
        try
        {
            if (File.Exists(iconPath))
            {
                return new Icon(iconPath);
            }
        }
        catch
        {
        }

        try
        {
            string? executablePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(executablePath))
            {
                Icon? extracted = Icon.ExtractAssociatedIcon(executablePath);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch
        {
        }

        return (Icon)SystemIcons.Application.Clone();
    }
}

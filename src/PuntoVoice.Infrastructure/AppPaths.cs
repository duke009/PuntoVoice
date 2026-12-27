namespace PuntoVoice.Infrastructure;

public sealed class AppPaths
{
    public AppPaths(string? baseDirectory = null)
    {
        BaseDirectory = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PuntoVoice");
        ModelsDirectory = Path.Combine(BaseDirectory, "models");
        TextModelsDirectory = Path.Combine(BaseDirectory, "text-models");
        LogsDirectory = Path.Combine(BaseDirectory, "logs");
        SettingsFile = Path.Combine(BaseDirectory, "settings.json");
    }

    public string BaseDirectory { get; }

    public string ModelsDirectory { get; }

    public string TextModelsDirectory { get; }

    public string LogsDirectory { get; }

    public string SettingsFile { get; }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(ModelsDirectory);
        Directory.CreateDirectory(TextModelsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}

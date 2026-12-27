namespace PuntoVoice.Core;

public enum InjectionMode
{
    UnicodeTyping = 0,
    ClipboardPaste = 1
}

public sealed record AppSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public string ModelId { get; init; } = "base";

    public InjectionMode InjectionMode { get; init; } = InjectionMode.UnicodeTyping;

    public bool AppendTrailingSpace { get; init; } = true;

    public bool ShowOverlay { get; init; } = true;

    public bool LaunchAtStartup { get; init; }

    public bool UseGpu { get; init; } = true;

    public bool UseTextPostProcessing { get; init; } = true;

    public int TextPostProcessingTimeoutMs { get; init; } = 8_000;

    public int InputDeviceNumber { get; init; } = -1;

    public int MinRecordingDurationMs { get; init; } = 350;

    public int ThreadCount { get; init; }

    public double SilenceRmsThreshold { get; init; } = 0.0008;

    public AppSettings Normalize()
    {
        string modelId = string.IsNullOrWhiteSpace(ModelId) ? "base" : ModelId.Trim().ToLowerInvariant();
        InjectionMode injectionMode = Enum.IsDefined(InjectionMode) ? InjectionMode : InjectionMode.UnicodeTyping;
        int inputDeviceNumber = InputDeviceNumber < -1 ? -1 : InputDeviceNumber;
        int minRecordingDurationMs = Math.Clamp(MinRecordingDurationMs <= 0 ? 350 : MinRecordingDurationMs, 100, 5_000);
        int threadCount = Math.Clamp(ThreadCount, 0, 64);
        int textPostProcessingTimeoutMs = Math.Clamp(
            TextPostProcessingTimeoutMs <= 0 ? 8_000 : TextPostProcessingTimeoutMs,
            1_000,
            30_000);
        double silenceThreshold = double.IsNaN(SilenceRmsThreshold) || double.IsInfinity(SilenceRmsThreshold)
            ? 0.0008d
            : Math.Clamp(SilenceRmsThreshold, 0d, 0.1d);

        return this with
        {
            Version = CurrentVersion,
            ModelId = modelId,
            InjectionMode = injectionMode,
            InputDeviceNumber = inputDeviceNumber,
            MinRecordingDurationMs = minRecordingDurationMs,
            ThreadCount = threadCount,
            TextPostProcessingTimeoutMs = textPostProcessingTimeoutMs,
            SilenceRmsThreshold = silenceThreshold
        };
    }
}

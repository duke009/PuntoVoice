namespace PuntoVoice.Core;

public enum ModelProgressStage
{
    Downloading = 0,
    Loading = 1
}

public sealed record ModelProgress(
    string ModelId,
    ModelProgressStage Stage,
    long BytesReceived = 0,
    long? TotalBytes = null)
{
    public double? Fraction =>
        TotalBytes is > 0
            ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0d, 1d)
            : null;
}

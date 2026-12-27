namespace PuntoVoice.Core;

public enum VoiceInputState
{
    Idle = 0,
    Recording = 1,
    Recognizing = 2,
    Polishing = 3,
    Injecting = 4
}

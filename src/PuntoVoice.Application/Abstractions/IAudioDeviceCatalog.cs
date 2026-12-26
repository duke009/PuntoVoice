using PuntoVoice.Core;

namespace PuntoVoice.Application.Abstractions;

public interface IAudioDeviceCatalog
{
    IReadOnlyList<AudioDeviceInfo> GetInputDevices();
}

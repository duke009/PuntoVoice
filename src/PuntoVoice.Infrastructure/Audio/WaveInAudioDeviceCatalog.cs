using NAudio.Wave;
using PuntoVoice.Application.Abstractions;
using PuntoVoice.Core;

namespace PuntoVoice.Infrastructure.Audio;

public sealed class WaveInAudioDeviceCatalog : IAudioDeviceCatalog
{
    private readonly IAppLogger _logger;

    public WaveInAudioDeviceCatalog(IAppLogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<AudioDeviceInfo> GetInputDevices()
    {
        var devices = new List<AudioDeviceInfo>();
        try
        {
            int count = WaveIn.DeviceCount;
            for (int index = 0; index < count; index++)
            {
                WaveInCapabilities capabilities = WaveIn.GetCapabilities(index);
                string name = string.IsNullOrWhiteSpace(capabilities.ProductName)
                    ? $"Микрофон {index + 1}"
                    : capabilities.ProductName.Trim();
                devices.Add(new AudioDeviceInfo(index, name));
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Не удалось получить список микрофонов.", ex);
        }

        return devices;
    }
}

namespace PuntoVoice.Infrastructure.Speech;

public sealed class ModelProvisioningException : Exception
{
    public ModelProvisioningException(string message)
        : base(message)
    {
    }

    public ModelProvisioningException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

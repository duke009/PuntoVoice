namespace PuntoVoice.Infrastructure.Input;

public sealed class TextInjectionException : Exception
{
    public TextInjectionException(string message)
        : base(message)
    {
    }

    public TextInjectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

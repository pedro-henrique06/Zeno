namespace Zeno.Application.Exceptions;

/// <summary>Falha de autorizacao ou de token com o Banco MCP. A mensagem pode ser mostrada ao usuario.</summary>
public class OpenFinanceAuthException : Exception
{
    public OpenFinanceAuthException(string message, int? providerStatusCode = null) : base(message)
    {
        ProviderStatusCode = providerStatusCode;
    }

    public int? ProviderStatusCode { get; }
}

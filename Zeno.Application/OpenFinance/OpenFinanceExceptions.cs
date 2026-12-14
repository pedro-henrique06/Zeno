namespace Zeno.Application.OpenFinance;

/// <summary>O usuário não tem acesso a conexões bancárias (recurso do plano pago).</summary>
public sealed class OpenFinanceNotEntitledException : Exception
{
    public OpenFinanceNotEntitledException()
        : base("Conexão bancária é um recurso do plano pago.")
    {
    }
}

/// <summary>A conexão não existe ou não pertence ao usuário autenticado.</summary>
public sealed class OpenFinanceConnectionNotFoundException : Exception
{
    public OpenFinanceConnectionNotFoundException()
        : base("Conexão não encontrada para este usuário.")
    {
    }
}

/// <summary>Falha ao falar com o provedor (rede, status HTTP ou resposta inesperada).</summary>
public sealed class ProviderException : Exception
{
    public ProviderException(string message, int? statusCode = null, bool retryable = false)
        : base(message)
    {
        StatusCode = statusCode;
        Retryable = retryable;
    }

    public int? StatusCode { get; }

    public bool Retryable { get; }
}

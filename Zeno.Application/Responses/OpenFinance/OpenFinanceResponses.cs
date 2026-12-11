namespace Zeno.Application.Responses.OpenFinance;

public record OpenFinanceStatusResponse(bool Connected);

public record OpenFinanceAuthorizationResponse(string AuthorizationUrl);

using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Zeno.Application.Exceptions;
using Zeno.Application.Services;
using Zeno.Domain.Interfaces;
using Zeno.Domain.OpenFinance;

namespace Zeno.Tests;

public class OpenFinanceAuthServiceTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly FakeHandler _handler = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly Mock<IOpenFinanceConnectionRepository> _repo = new();
    private readonly OpenFinanceOptions _options = new()
    {
        ClientId = "client-test",
        RedirectUri = "http://localhost/callback",
        AuthorizationEndpoint = "https://auth.test/authorize",
        TokenEndpoint = "https://auth.test/token",
        RevocationEndpoint = "https://auth.test/revoke"
    };

    private OpenFinanceAuthService CreateService() =>
        new(new HttpClient(_handler), _cache, _repo.Object, Options.Create(_options), NullLogger<OpenFinanceAuthService>.Instance);

    [Fact]
    public async Task CompleteAuthorization_SendsVerifierThatMatchesTheChallenge()
    {
        var service = CreateService();
        var authorize = ParseForm(new Uri(service.CreateAuthorizationUrl(_userId)).Query.TrimStart('?'));

        _handler.Responder = _ => TokenResponse("at-1", "rt-1", 3600);
        OpenFinanceConnection? saved = null;
        _repo.Setup(r => r.GetByUserAsync(_userId)).ReturnsAsync((OpenFinanceConnection?)null);
        _repo.Setup(r => r.UpsertAsync(It.IsAny<OpenFinanceConnection>()))
            .Callback<OpenFinanceConnection>(c => saved = c)
            .Returns(Task.CompletedTask);

        await service.CompleteAuthorizationAsync("code-1", authorize["state"]);

        var tokenRequest = ParseForm(_handler.Requests.Single().Body);
        var expectedChallenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(tokenRequest["code_verifier"])));
        Assert.Equal("S256", authorize["code_challenge_method"]);
        Assert.Equal(expectedChallenge, authorize["code_challenge"]);
        Assert.Equal("authorization_code", tokenRequest["grant_type"]);
        Assert.Equal("code-1", tokenRequest["code"]);
        Assert.NotNull(saved);
        Assert.Equal(_userId, saved.UserId);
        Assert.Equal("at-1", saved.AccessToken);
        Assert.Equal("rt-1", saved.RefreshToken);
    }

    [Fact]
    public async Task CompleteAuthorization_StateIsSingleUse()
    {
        var service = CreateService();
        var state = ParseForm(new Uri(service.CreateAuthorizationUrl(_userId)).Query.TrimStart('?'))["state"];
        _handler.Responder = _ => TokenResponse("at-1", "rt-1", 3600);

        await service.CompleteAuthorizationAsync("code-1", state);

        await Assert.ThrowsAsync<OpenFinanceAuthException>(() => service.CompleteAuthorizationAsync("code-1", state));
    }

    [Fact]
    public async Task CompleteAuthorization_UnknownState_ThrowsWithoutCallingProvider()
    {
        await Assert.ThrowsAsync<OpenFinanceAuthException>(() => CreateService().CompleteAuthorizationAsync("code", "forged"));

        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task GetAccessToken_ValidToken_ReturnsItWithoutCallingProvider()
    {
        _repo.Setup(r => r.GetByUserAsync(_userId)).ReturnsAsync(new OpenFinanceConnection
        {
            UserId = _userId,
            AccessToken = "still-valid",
            RefreshToken = "rt",
            AccessTokenExpiresAt = DateTime.UtcNow.AddHours(1)
        });

        var token = await CreateService().GetAccessTokenAsync(_userId);

        Assert.Equal("still-valid", token);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task GetAccessToken_Expired_RefreshesAndStoresRotatedRefreshToken()
    {
        var connection = new OpenFinanceConnection
        {
            UserId = _userId,
            AccessToken = "old",
            RefreshToken = "rt-old",
            AccessTokenExpiresAt = DateTime.UtcNow.AddMinutes(-5)
        };
        _repo.Setup(r => r.GetByUserAsync(_userId)).ReturnsAsync(connection);
        _handler.Responder = _ => TokenResponse("new", "rt-new", 3600);

        var token = await CreateService().GetAccessTokenAsync(_userId);

        Assert.Equal("new", token);
        var form = ParseForm(_handler.Requests.Single().Body);
        Assert.Equal("refresh_token", form["grant_type"]);
        Assert.Equal("rt-old", form["refresh_token"]);
        Assert.Equal("rt-new", connection.RefreshToken);
        _repo.Verify(r => r.UpsertAsync(connection), Times.Once);
    }

    [Fact]
    public async Task GetAccessToken_RefreshRejected_RemovesConnectionAndReturnsNull()
    {
        _repo.Setup(r => r.GetByUserAsync(_userId)).ReturnsAsync(new OpenFinanceConnection
        {
            UserId = _userId,
            RefreshToken = "rt",
            AccessTokenExpiresAt = DateTime.UtcNow.AddMinutes(-5)
        });
        _handler.Responder = _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"error\":\"invalid_grant\"}")
        };

        var token = await CreateService().GetAccessTokenAsync(_userId);

        Assert.Null(token);
        _repo.Verify(r => r.DeleteByUserAsync(_userId), Times.Once);
    }

    private static HttpResponseMessage TokenResponse(string accessToken, string refreshToken, int expiresIn) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $"{{\"access_token\":\"{accessToken}\",\"refresh_token\":\"{refreshToken}\",\"expires_in\":{expiresIn}}}")
        };

    private static Dictionary<string, string> ParseForm(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Uri, string Body)> Requests { get; } = new();

        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!, body));
            return Responder(request);
        }
    }
}

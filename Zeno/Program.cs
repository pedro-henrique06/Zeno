using System.Text;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Zeno.Application.Interfaces;
using Zeno.Application.Services;
using Zeno.Infrastructure.SQL.Extentions;
using Zeno.Services;
using Zeno.Services.OpenFinance;
using Zeno.Services.Push;

var builder = WebApplication.CreateBuilder(args);

// ============================================
// VALIDAÇÃO DE CONFIGURAÇÃO OBRIGATÓRIA
// ============================================
var requiredConfigs = new Dictionary<string, string>
{
    { "Jwt:Key", builder.Configuration["Jwt:Key"] ?? "" },
    { "Jwt:Issuer", builder.Configuration["Jwt:Issuer"] ?? "" },
    { "Database:ConnectionString", builder.Configuration["Database:ConnectionString"] ?? "" },
    { "Encryption:Key", builder.Configuration["Encryption:Key"] ?? "" }
};

var missingConfigs = requiredConfigs.Where(c => string.IsNullOrWhiteSpace(c.Value)).Select(c => c.Key).ToList();

if (missingConfigs.Any())
{
    var errorMessage = $"[CONFIG ERROR] Configurações obrigatórias faltando: {string.Join(", ", missingConfigs)}\n" +
                       "Por favor, configure as seguintes variáveis de ambiente:\n" +
                       "  - Jwt__Key (mínimo 32 caracteres)\n" +
                       "  - Jwt__Issuer\n" +
                       "  - Database__ConnectionString\n" +
                       "  - Encryption__Key";
    throw new InvalidOperationException(errorMessage);
}

// Validação específica para JWT Key (mínimo 32 caracteres)
var jwtKey = builder.Configuration["Jwt:Key"]!;
if (jwtKey.Length < 32)
{
    throw new InvalidOperationException($"[CONFIG ERROR] Jwt:Key deve ter pelo menos 32 caracteres. Tamanho atual: {jwtKey.Length}");
}

// Validação da string de conexão do banco de dados
var dbConnectionString = builder.Configuration["Database:ConnectionString"]!;
if (!string.IsNullOrEmpty(dbConnectionString) && dbConnectionString.Contains("Host=") && dbConnectionString.Contains("Port="))
{
    throw new InvalidOperationException(
        "[CONFIG ERROR] A string de conexão parece ser PostgreSQL/MySQL, mas o banco de dados atual é MongoDB.\n" +
        "Por favor, use uma string de conexão MongoDB (ex: mongodb://user:pass@host:port/database)");
}

var jwtIssuer = builder.Configuration["Jwt:Issuer"]!;
var jwtExpireHours = int.Parse(builder.Configuration["Jwt:ExpireHours"] ?? "2");

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "Zeno.API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Authorization header. Exemplo: 'Bearer {token}'",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});
builder.Services.AddValidatorsFromAssemblyContaining<Zeno.Application.Validators.CreateEntryRequestValidator>();
if (builder.Configuration["Encryption:Key"]!.Length < 32)
    Console.WriteLine("[Security] Encryption__Key has fewer than 32 characters. Use a long random value (and keep a backup of it: without the key encrypted data cannot be recovered).");
var connStr = builder.Configuration["Database:ConnectionString"]!;
builder.Services.AddInfrastructureSQL(connStr, builder.Configuration["Encryption:Key"]!);
builder.Services.AddScoped<IEntryService, EntryService>();
builder.Services.AddScoped<ITagService, TagService>();
builder.Services.AddScoped<IMonthlyExpenseCategoryService, MonthlyExpenseCategoryService>();
builder.Services.AddScoped<IBalanceService, BalanceService>();
builder.Services.AddScoped<ISummaryService, SummaryService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IAccountDeletionService, AccountDeletionService>();
builder.Services.AddScoped<IPasswordResetService, PasswordResetService>();
builder.Services.AddHttpClient<IExchangeRateService, ExchangeRateService>();
builder.Services.AddHttpClient<IAppleIdentityTokenValidator, AppleIdentityTokenValidator>();
builder.Services.AddHttpClient<IEmailSender, ResendEmailSender>();
builder.Services.AddHttpClient<IAppleTokenService, AppleTokenService>();
builder.Services.Configure<OpenFinanceOptions>(builder.Configuration.GetSection(OpenFinanceOptions.SectionName));
builder.Services.AddHttpClient<IOpenFinanceClient, OpenFinanceClient>();
builder.Services.AddHttpClient<IOpenFinanceAuthService, OpenFinanceAuthService>();
builder.Services.AddScoped<IOpenFinanceSyncService, OpenFinanceSyncService>();
builder.Services.AddScoped<IHouseService, HouseService>();
builder.Services.AddScoped<IHouseBudgetService, HouseBudgetService>();
builder.Services.AddScoped<IGoalService, GoalService>();
builder.Services.AddScoped<IWidgetService, WidgetService>();
builder.Services.AddScoped<ICaptureService, CaptureService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IPushNotificationService, PushNotificationService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddSingleton<ITokenBlacklistService, TokenBlacklistService>();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddMemoryCache();

builder.Services.Configure<PushOptions>(builder.Configuration.GetSection(PushOptions.SectionName));

// Open Finance: o provedor é escolhido na subida. Mock só em Development, para nunca
// mostrar um banco falso a um usuário real.
builder.Services.Configure<OpenFinanceOptions>(builder.Configuration.GetSection(OpenFinanceOptions.SectionName));
builder.Services.AddScoped<IOpenFinanceService, OpenFinanceService>();
builder.Services.AddSingleton<IOpenFinanceEntitlement, OpenFinanceEntitlement>();
builder.Services.AddSingleton<IOpenFinanceProvider>(sp =>
{
    var openFinance = sp.GetRequiredService<IOptions<OpenFinanceOptions>>();
    var options = openFinance.Value;

    switch (options.Provider)
    {
        case "banco-mcp":
            if (string.IsNullOrWhiteSpace(options.BancoMcp.ApiKey))
                throw new InvalidOperationException("[CONFIG ERROR] OpenFinance:BancoMcp:ApiKey é obrigatório quando OpenFinance:Provider = banco-mcp.");
            if (string.IsNullOrWhiteSpace(options.BancoMcp.InstallId))
                throw new InvalidOperationException("[CONFIG ERROR] OpenFinance:BancoMcp:InstallId (mi_...) é obrigatório.");
            if (string.IsNullOrWhiteSpace(options.BancoMcp.WebhookSecret))
                throw new InvalidOperationException("[CONFIG ERROR] OpenFinance:BancoMcp:WebhookSecret é obrigatório: sem ele todo webhook é rejeitado.");
            if (!Uri.TryCreate(options.RedirectUri, UriKind.Absolute, out var redirect) ||
                (redirect.Scheme != Uri.UriSchemeHttps && !redirect.IsLoopback))
                throw new InvalidOperationException("[CONFIG ERROR] OpenFinance:RedirectUri deve ser uma URL https (http só em localhost).");

            var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
            return new BancoMcpProvider(
                new HttpClient(handler),
                openFinance,
                sp.GetRequiredService<ILogger<BancoMcpProvider>>());

        case "mock":
            if (!sp.GetRequiredService<IHostEnvironment>().IsDevelopment())
                throw new InvalidOperationException("[CONFIG ERROR] OpenFinance:Provider = mock só é permitido em Development.");

            return new MockOpenFinanceProvider();

        default:
            throw new InvalidOperationException($"[CONFIG ERROR] OpenFinance:Provider desconhecido: '{options.Provider}'.");
    }
});

// A implementacao e escolhida na subida: sem credencial completa o envio vira log,
// e a API passa a responder pushConfigured = false em vez de falhar silenciosamente.
builder.Services.AddSingleton<IPushNotificationSender>(sp =>
{
    var pushOptions = sp.GetRequiredService<IOptions<PushOptions>>();

    // PooledConnectionLifetime evita DNS obsoleto num HttpClient de vida longa.
    var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
    var httpClient = new HttpClient(handler);

    // Tokens web/FCM: sem credencial completa do Firebase o envio vira log.
    IPushNotificationSender fallback = pushOptions.Value.Firebase.IsComplete
        ? new FirebasePushNotificationSender(httpClient, pushOptions, sp.GetRequiredService<ILogger<FirebasePushNotificationSender>>())
        : new LoggingPushNotificationSender(sp.GetRequiredService<ILogger<LoggingPushNotificationSender>>());

    // Tokens do app nativo (Expo) saem pelo servico do Expo, que nao exige credencial no servidor.
    var expo = new ExpoPushNotificationSender(httpClient, pushOptions, sp.GetRequiredService<ILogger<ExpoPushNotificationSender>>());

    return new RoutingPushNotificationSender(expo, fallback);
});

builder.Services.AddHostedService<NotificationHostedService>();
builder.Services.AddHostedService<DailyNotificationJob>();
builder.Services.AddHostedService<EncryptionMigrationService>();
builder.Services.AddHealthChecks();

var jwtSettings = builder.Configuration.GetSection("Jwt");
var key = Encoding.UTF8.GetBytes(jwtSettings["Key"]!);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultSignInScheme = "External";
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtSettings["Issuer"],
        ValidAudience = jwtSettings["Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(key)
    };

    options.Events = new JwtBearerEvents
    {
        OnAuthenticationFailed = context =>
        {
            Console.WriteLine($"[JWT AUTH FAILED] {context.Exception}");
            return Task.CompletedTask;
        },
        OnTokenValidated = context =>
        {
            var blacklist = context.HttpContext.RequestServices.GetRequiredService<ITokenBlacklistService>();
            var jti = context.Principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti)?.Value;
            if (jti is not null && blacklist.IsRevoked(jti))
            {
                context.Fail("Token revogado.");
            }
            return Task.CompletedTask;
        }
    };
})
.AddCookie("External");

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.SetIsOriginAllowed(_ => true)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services.AddAuthorization();
builder.Services.AddZenoRateLimiting();

var app = builder.Build();

// Resolve o provedor já na subida: configuração inválida do Open Finance falha aqui, não no primeiro request.
_ = app.Services.GetRequiredService<IOpenFinanceProvider>();

using (var scope = app.Services.CreateScope())
{
    var mongoContext = scope.ServiceProvider.GetRequiredService<Zeno.Infrastructure.SQL.Context.ZenoMongoContext>();
    await mongoContext.CreateIndexesAsync();
}

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "Zeno.API v1");
});

app.UseCors();

// A API roda atras do proxy da hospedagem, que acrescenta o IP real do cliente ao fim do X-Forwarded-For.
// Sem confiar nele todo mundo apareceria com o IP do proxy e dividiria o mesmo limite de requisicoes.
var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedHeaders.KnownIPNetworks.Clear();
forwardedHeaders.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeaders);

app.UseRateLimiter();

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Unhandled Exception] {ex.Message}");
        throw;
    }
});

app.UseExceptionHandler("/error");

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health");

app.MapControllers();

app.Run();

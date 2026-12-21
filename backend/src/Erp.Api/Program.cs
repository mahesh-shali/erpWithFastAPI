using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Erp.Api.Data;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Prometheus;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

// ---------- Options ----------
builder.Services.Configure<JwtOptions>(o =>
{
    o.Secret = cfg["JWT_SECRET"] ?? cfg["Jwt:Secret"] ?? throw new InvalidOperationException("JWT secret missing");
    o.Issuer = cfg["JWT_ISSUER"] ?? cfg["Jwt:Issuer"] ?? "erp-api";
    o.Audience = cfg["JWT_AUDIENCE"] ?? cfg["Jwt:Audience"] ?? "erp-clients";
    o.AccessTokenMinutes = cfg.GetValue("Jwt:AccessTokenMinutes", 15);
});
builder.Services.Configure<LoginSessionOptions>(cfg.GetSection("Auth"));
var jwtSecret = cfg["JWT_SECRET"] ?? cfg["Jwt:Secret"]!;
if (Encoding.UTF8.GetByteCount(jwtSecret) < 32)
    throw new InvalidOperationException("JWT secret must be at least 32 bytes (HS256).");

var billingOptions = BillingOptions.FromConfiguration(cfg);
var gspOptions = GspOptions.FromConfiguration(cfg);

// ---------- Production guard rails: fail fast on dev defaults ----------
if (builder.Environment.IsProduction())
{
    if (jwtSecret.StartsWith("change-me", StringComparison.Ordinal))
        throw new InvalidOperationException("Production is using the placeholder JWT secret. Set JWT_SECRET.");
    if (cfg.GetValue("Database:SeedDemoData", false) || args.Contains("--seed"))
        throw new InvalidOperationException("Demo seed data (known admin password) is not allowed in Production.");
    if (cfg.GetValue("Database:MigrateOnStartup", false))
        throw new InvalidOperationException("Run migrations as a one-off job (--migrate), not on every Production pod.");
    // Test keys accept made-up cards: anyone could unlock a paid plan for nothing. A demo site may say so explicitly.
    if (billingOptions.UsesTestKeys && !billingOptions.AllowTestKeysInProduction)
        throw new InvalidOperationException("Production is using Razorpay test keys. Set the live RAZORPAY_KEY_ID / RAZORPAY_KEY_SECRET, leave them empty, "
            + "or, for a demo site without real customers, set RAZORPAY_ALLOW_TEST_KEYS=true.");
}

// ---------- Data ----------
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
builder.Services.AddDbContext<ErpDbContext>(o => o
    .UseNpgsql(cfg.GetConnectionString("Postgres"), npg => npg.EnableRetryOnFailure(3))
    .UseSnakeCaseNamingConvention());

var redis = cfg.GetConnectionString("Redis");
if (!string.IsNullOrWhiteSpace(redis))
    builder.Services.AddStackExchangeRedisCache(o => { o.Configuration = redis; o.InstanceName = "erp:"; });
else
    builder.Services.AddDistributedMemoryCache(); // local dev / tests

// ---------- App services ----------
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IPasswordHasher, BCryptPasswordHasher>();
builder.Services.AddSingleton<ITokenService, TokenService>();
builder.Services.AddScoped<ISessionService, SessionService>();
builder.Services.AddScoped<IPermissionService, PermissionService>();
builder.Services.AddScoped<IMasterService, MasterService>();
builder.Services.AddScoped<ISessionAdminService, SessionAdminService>();
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider, PagePolicyProvider>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PageRequirementHandler>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<ITwoFactorService, TwoFactorService>();
builder.Services.AddScoped<IAccountService, AccountService>();
builder.Services.AddSingleton<ILoginThrottle, LoginThrottle>();
builder.Services.AddHostedService<SessionCleanupService>();
builder.Services.AddScoped<IOrderService, OrderService>();
builder.Services.AddScoped<IProductService, ProductService>();
builder.Services.AddScoped<IItemMasterService, ItemMasterService>();
builder.Services.AddScoped<IMasterUploadService, MasterUploadService>();
builder.Services.AddScoped<IEngineeringMasterService, EngineeringMasterService>();
builder.Services.AddScoped<IGeneralMasterService, GeneralMasterService>();
builder.Services.AddScoped<IBomService, BomService>();
builder.Services.AddScoped<IStockPosting, StockPosting>();
builder.Services.AddScoped<IInventoryService, InventoryService>();
builder.Services.AddScoped<ICustomerPoService, CustomerPoService>();
builder.Services.AddScoped<IPurchaseOrderService, PurchaseOrderService>();
builder.Services.AddScoped<IApprovalService, ApprovalService>();
builder.Services.AddScoped<IQuotationService, QuotationService>();
builder.Services.AddScoped<ILeadService, LeadService>();
builder.Services.AddScoped<IEnquiryService, EnquiryService>();
builder.Services.AddScoped<IChecklistService, Checklists>();
builder.Services.AddScoped<IDeliveryChallanService, DeliveryChallanService>();
builder.Services.AddScoped<IProformaInvoiceService, ProformaInvoiceService>();
builder.Services.AddScoped<ICreditNoteService, CreditNoteService>();
builder.Services.AddScoped<ILabourWorkOrderService, LabourWorkOrderService>();
builder.Services.AddScoped<ILabourChallanService, LabourChallanService>();
builder.Services.AddScoped<ILabourInvoiceService, LabourInvoiceService>();
builder.Services.AddScoped<ICurrencyService, CurrencyService>();
builder.Services.AddScoped<IGoodsReceiptService, GoodsReceiptService>();
builder.Services.AddScoped<IStoreCreditNoteService, StoreCreditNoteService>();
builder.Services.AddScoped<ISubcontractOrderService, SubcontractOrderService>();
builder.Services.AddScoped<ISubcontractChallanService, SubcontractChallanService>();
builder.Services.AddScoped<IPurchaseBillService, PurchaseBillService>();
builder.Services.AddScoped<IDebitNoteService, DebitNoteService>();
builder.Services.AddScoped<IWorkOrderService, WorkOrderService>();
builder.Services.AddScoped<ISalesInvoiceService, SalesInvoiceService>();
builder.Services.AddScoped<IStockDetailsService, StockDetailsService>();
builder.Services.AddScoped<IPrintTemplateService, PrintTemplateService>();
builder.Services.AddScoped<IPrintTemplateScope, PrintTemplateScope>();
builder.Services.AddScoped<IDocumentPrintService, DocumentPrintService>();
// Paid plans (Razorpay) and the e-invoices / e-way bills they unlock (GST Suvidha Provider). Without keys both are simulated
// in Development and in tests; anywhere else they answer "not set up".
builder.Services.AddSingleton(billingOptions);
builder.Services.AddSingleton(gspOptions);
builder.Services.AddSingleton(new GspTokenProtector(jwtSecret));
var maySimulate = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
if (maySimulate && !billingOptions.HasKeys) builder.Services.AddSingleton<IPaymentGateway, SimulatedGateway>();
else builder.Services.AddHttpClient<IPaymentGateway, RazorpayGateway>();
if (maySimulate && gspOptions.BaseUrl.Length == 0) builder.Services.AddSingleton<IGspClient, SimulatedGsp>();
else builder.Services.AddHttpClient<IGspClient, ClearTaxClient>(c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddScoped<IBillingService, BillingService>();
builder.Services.AddScoped<IGstDocumentService, GstDocumentService>();
builder.Services.AddScoped<IGstr1Service, Gstr1Service>();
builder.Services.AddScoped<ITallyService, TallyService>();
builder.Services.AddScoped<IGeneralLedgerService, GeneralLedgerService>();
builder.Services.AddScoped<IFinancialStatementService, FinancialStatementService>();
builder.Services.AddScoped<IJournalService, JournalService>();
builder.Services.AddScoped<IBankingService, BankingService>();
builder.Services.AddScoped<IExpenseBillService, ExpenseBillService>();
// End-to-end encrypted chat: ciphertext store + live event fan-out (Redis pub/sub across API replicas)
builder.Services.AddScoped<IChatService, ChatService>();
builder.Services.AddSingleton<ChatEventBus>();
builder.Services.AddSingleton<IChatEventBus>(sp => sp.GetRequiredService<ChatEventBus>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ChatEventBus>());
// Email (new-device sign-in alerts): queued and sent in the background; logged only when SMTP isn't configured
var emailOptions = EmailOptions.FromConfiguration(cfg);
builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(emailOptions));
if (emailOptions.IsConfigured) builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
else builder.Services.AddSingleton<IEmailSender, LogOnlyEmailSender>();
builder.Services.AddSingleton<EmailDispatcher>();
builder.Services.AddSingleton<IEmailQueue>(sp => sp.GetRequiredService<EmailDispatcher>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<EmailDispatcher>());
builder.Services.AddScoped<ILoginAlertService, LoginAlertService>();
// AI assistant (POST /api/ai/chat). AiService:Transport picks how the API reaches the AI service:
//  grpc (default): internal gRPC, plaintext h2c on the private network. dns:///host:port resolves every replica
//                  and round-robins calls (one HTTP/2 connection would pin one pod).
//  http:           REST POST {BaseUrl}/ai/chat, e.g. over the AI service's public HTTPS URL when the private
//                  network can't reach it (Render free instances only receive public traffic).
builder.Services.Configure<AiServiceOptions>(cfg.GetSection("AiService"));
var aiOptions = cfg.GetSection("AiService").Get<AiServiceOptions>() ?? new AiServiceOptions();
var aiTransport = aiOptions.Transport.Trim().ToLowerInvariant();
if (aiTransport == AiServiceOptions.Http)
{
    var aiBaseUrl = new Uri(aiOptions.BaseUrl.TrimEnd('/') + "/");
    if (builder.Environment.IsProduction() && aiBaseUrl.Scheme != Uri.UriSchemeHttps)
        throw new InvalidOperationException("AiService:BaseUrl must be https:// in Production (it carries users' tokens).");
    builder.Services.AddHttpClient<IAiAssistantGateway, HttpAiAssistantGateway>(c =>
    {
        c.BaseAddress = aiBaseUrl;
        c.Timeout = Timeout.InfiniteTimeSpan; // the gateway applies AiService:TimeoutSeconds itself
    });
}
else if (aiTransport != AiServiceOptions.Grpc)
{
    throw new InvalidOperationException($"AiService:Transport must be '{AiServiceOptions.Grpc}' or '{AiServiceOptions.Http}'.");
}
else
{
    var aiGrpcUrl = new Uri(aiOptions.GrpcUrl);
    builder.Services.AddGrpcClient<Erp.Api.Grpc.Ai.AiAssistant.AiAssistantClient>(o => o.Address = aiGrpcUrl)
        .ConfigureChannel(c =>
        {
            c.MaxReceiveMessageSize = 8 * 1024 * 1024; // up to max_result_rows rows
            c.ServiceConfig = new Grpc.Net.Client.Configuration.ServiceConfig
            {
                LoadBalancingConfigs = { new Grpc.Net.Client.Configuration.RoundRobinConfig() }
            };
            if (aiGrpcUrl.Scheme == "dns") c.Credentials = Grpc.Core.ChannelCredentials.Insecure;
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            EnableMultipleHttp2Connections = true,
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            KeepAlivePingDelay = TimeSpan.FromSeconds(60),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
        });
    builder.Services.AddTransient<IAiAssistantGateway, GrpcAiAssistantGateway>();
}

// ---------- Auth ----------
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = cfg["JWT_ISSUER"] ?? cfg["Jwt:Issuer"] ?? "erp-api",
            ValidateAudience = true, ValidAudience = cfg["JWT_AUDIENCE"] ?? cfg["Jwt:Audience"] ?? "erp-clients",
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            RoleClaimType = AuthClaims.Role,
            NameClaimType = "sub",
        };
        // A valid signature isn't enough: the token's login session must still be active
        // (not logged out, revoked, or expired). Cached in Redis, see SessionService.IsActiveAsync.
        // And it must come from the browser it was issued to, see TokenBinding.
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                ctx.Token = WebSession.TokenFrom(ctx.Request); // the web app's cookie; null = use the Authorization header
                return Task.CompletedTask;
            },
            OnTokenValidated = async ctx =>
            {
                var sid = ctx.Principal?.FindFirstValue(AuthClaims.SessionId);
                if (!TokenBinding.Matches(ctx.Principal?.FindFirstValue(AuthClaims.Binding),
                        ctx.Request.Cookies[TokenBinding.CookieName]))
                {
                    // Also happens when someone signs in as another user in a second tab, so the session stays alive.
                    ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Erp.Api.TokenBinding")
                        .LogWarning("Access token of session {SessionId} refused: not sent by the browser it was issued to ({Ip})",
                            sid, ctx.HttpContext.Connection.RemoteIpAddress);
                    ctx.Fail("The token was issued to another browser.");
                    return;
                }
                var sessions = ctx.HttpContext.RequestServices.GetRequiredService<ISessionService>();
                if (!Guid.TryParse(sid, out var id) || !await sessions.IsActiveAsync(id, ctx.HttpContext.RequestAborted))
                    ctx.Fail("Session is no longer active.");
            }
        };
    });
builder.Services.AddAuthorization();

// ---------- Rate limiting (per user / per IP) ----------
// Defaults are the production limits; the local load-test environment raises them (RateLimit__* env vars)
// because every k6 virtual user comes from the same IP.
var perUserBurst = cfg.GetValue("RateLimit:PerUserBurst", 100);
var perUserPerSecond = cfg.GetValue("RateLimit:PerUserPerSecond", 50);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetTokenBucketLimiter(
            ctx.User.FindFirstValue("sub") ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
            _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = perUserBurst, TokensPerPeriod = perUserPerSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                QueueLimit = 0, AutoReplenishment = true
            }));
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = cfg.GetValue("RateLimit:AuthPerMinute", 10), Window = TimeSpan.FromMinutes(1)
        }));
});

// ---------- Web ----------
// Malformed JSON -> generic "The input was not valid." instead of echoing System.Text.Json parser internals.
builder.Services.AddControllers().AddJsonOptions(o => o.AllowInputFormatterExceptionMessages = false);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddResponseCompression(o => { o.EnableForHttps = true; o.Providers.Add<BrotliCompressionProvider>(); });
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    // Each entry may itself be comma-separated (CORS_ORIGINS env var -> Cors__Origins__0)
    .WithOrigins((cfg.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
        .SelectMany(o => o.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .ToArray())
    .AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "ERP API", Version = "v1" });
    var scheme = new OpenApiSecurityScheme
    {
        Name = "Authorization", Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
    };
    c.AddSecurityDefinition("Bearer", scheme);
    c.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = [] });
});

var hc = builder.Services.AddHealthChecks();
if (!string.IsNullOrWhiteSpace(cfg.GetConnectionString("Postgres")))
    hc.AddNpgSql(cfg.GetConnectionString("Postgres")!, tags: ["ready"]);
if (!string.IsNullOrWhiteSpace(redis)) hc.AddRedis(redis, tags: ["ready"]);

var app = builder.Build();
if (!emailOptions.IsConfigured)
    app.Logger.LogWarning("SMTP is not fully configured (SMTP_HOST, SMTP_USERNAME, SMTP_PASSWORD): new-device sign-in alerts are only logged, not emailed.");
if (app.Environment.IsProduction() && billingOptions.UsesTestKeys)
    app.Logger.LogWarning("Razorpay TEST keys in Production (RAZORPAY_ALLOW_TEST_KEYS=true): no money is collected and anyone can get a paid plan.");

// ---------- Database (code-first) ----------
// `dotnet Erp.Api.dll --migrate [--seed]` applies EF Core migrations (and demo data), then exits.
// Use this as a one-off job before rolling out new API pods (docker-compose `migrator`, k8s Job).
var migrateOnly = args.Contains("--migrate");
var seed = args.Contains("--seed") || cfg.GetValue("Database:SeedDemoData", false);
if (migrateOnly || cfg.GetValue("Database:MigrateOnStartup", false))
    await DatabaseInitializer.RunAsync(app.Services, seed);
// `--platform-admin <email>` / `--revoke-platform-admin <email>` (after --migrate if both are given), then exits.
foreach (var (flag, grant) in new[] { ("--platform-admin", true), ("--revoke-platform-admin", false) })
{
    var i = Array.IndexOf(args, flag);
    if (i < 0) continue;
    if (i + 1 >= args.Length) throw new InvalidOperationException($"{flag} needs an email address.");
    await DatabaseInitializer.SetPlatformAdminAsync(app.Services, args[i + 1], grant);
    return;
}
if (migrateOnly) return;

var forwarded = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
// The API is only reachable through nginx / the ingress (another container, not loopback), so trust its
// X-Forwarded-* headers. Without this, every client looks like nginx's IP (breaks per-IP rate limits and
// session IPs) and HTTPS isn't detected (refresh cookie wouldn't get the Secure flag).
forwarded.KnownNetworks.Clear();
forwarded.KnownProxies.Clear();
// Number of proxies in front of the API: 1 for nginx; 2 for Netlify -> Render (both append to X-Forwarded-For).
forwarded.ForwardLimit = cfg.GetValue("Proxy:ForwardLimit", 1);
app.UseForwardedHeaders(forwarded);
// Prometheus metrics (request rate/latency per endpoint, GC, threads) for Grafana. Off by default: on hosts
// where the API is public (e.g. Render) /metrics would be world-readable. nginx/ingress never route /metrics.
var metricsEnabled = cfg.GetValue("Metrics:Enabled", false);
if (metricsEnabled) app.UseHttpMetrics();
app.UseSecurityHeaders(app.Environment.IsDevelopment());
app.UseExceptionHandler();
app.UseResponseCompression();
if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
// Probes are exempt from rate limiting: a 429 on a liveness probe under load would get a healthy pod restarted.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).DisableRateLimiting();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") }).DisableRateLimiting();
if (metricsEnabled) app.MapMetrics(); // GET /metrics

app.Run();

public partial class Program; // for WebApplicationFactory in integration tests

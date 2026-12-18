using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Tasks;
using Backgammon.Rules;
using Backgammon.Rules.Placeholder;
using Backgammon.Rules.Social;
using Backgammon.Rules.TavlaAI;
using Backgammon.Server.Auth;
using Backgammon.Server.Chat;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Hubs;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Leaderboard;
using Backgammon.Server.Matches;
using Backgammon.Server.Matchmaking;
using Backgammon.Server.Services;
using Backgammon.Server.Social;
using Backgammon.Server.Spectator;
using MagicOnion.Server;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseWindowsService(options => options.ServiceName = "BackgammonServer");

ConfigureLogging(builder);
ConfigureOptions(builder);
ConfigureKestrel(builder);
ConfigureServices(builder);

var app = builder.Build();

ConfigurePipeline(app);
InitializeDatabase(app);
ValidateContentFilter(app);
ValidateRules(app);

app.Lifetime.ApplicationStopping.Register(() =>
{
    var registry = app.Services.GetRequiredService<MatchSessionRegistry>();
    registry.ShutdownAsync().GetAwaiter().GetResult();
});

try
{
    app.Run();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "The server terminated unexpectedly.");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

static void ConfigureLogging(WebApplicationBuilder builder)
{
    var logDirectory = builder.Configuration["Logging:Directory"];
    if (string.IsNullOrWhiteSpace(logDirectory))
    {
        logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
    }

    Directory.CreateDirectory(logDirectory);

    Log.Logger = new LoggerConfiguration()
        .MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
        .Enrich.FromLogContext()
        .WriteTo.Console()
        .WriteTo.File(
            Path.Combine(logDirectory, "backgammon-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 30,
            shared: true)
        .CreateLogger();

    builder.Host.UseSerilog();
}

static void ConfigureOptions(WebApplicationBuilder builder)
{
    var services = builder.Services;
    var configuration = builder.Configuration;

    services.AddOptions<TransportOptions>().Bind(configuration.GetSection(TransportOptions.SectionName));
    services.AddOptions<RulesOptions>()
        .Bind(configuration.GetSection(RulesOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<AuthOptions>()
        .Bind(configuration.GetSection(AuthOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<MatchOptions>()
        .Bind(configuration.GetSection(MatchOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<MatchmakingOptions>()
        .Bind(configuration.GetSection(MatchmakingOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<ChatOptions>()
        .Bind(configuration.GetSection(ChatOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<LimitsOptions>()
        .Bind(configuration.GetSection(LimitsOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<SpectatorOptions>()
        .Bind(configuration.GetSection(SpectatorOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddSingleton<IValidateOptions<SpectatorOptions>, SpectatorOptionsValidator>();
    services.AddOptions<SocialOptions>()
        .Bind(configuration.GetSection(SocialOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<ModerationOptions>()
        .Bind(configuration.GetSection(ModerationOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<LeaderboardOptions>()
        .Bind(configuration.GetSection(LeaderboardOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    services.AddOptions<DatabaseOptions>()
        .Bind(configuration.GetSection(DatabaseOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
}

static void ConfigureKestrel(WebApplicationBuilder builder)
{
    builder.WebHost.ConfigureKestrel((context, kestrel) =>
    {
        var transport = context.Configuration.GetSection(TransportOptions.SectionName).Get<TransportOptions>()
            ?? new TransportOptions();
        var limits = context.Configuration.GetSection(LimitsOptions.SectionName).Get<LimitsOptions>()
            ?? new LimitsOptions();

        kestrel.AddServerHeader = false;
        kestrel.Limits.MaxRequestBodySize = limits.MaxMessageBytes;

        if (transport.Mode == TransportMode.Tls)
        {
            var certificate = LoadCertificate(transport.Tls);
            kestrel.ListenAnyIP(transport.GrpcPort, listen =>
            {
                listen.Protocols = HttpProtocols.Http2;
                listen.UseHttps(certificate);
            });
        }
        else
        {
            kestrel.ListenAnyIP(transport.GrpcPort, listen => listen.Protocols = HttpProtocols.Http2);
        }

        kestrel.ListenLocalhost(transport.HealthPort, listen => listen.Protocols = HttpProtocols.Http1);
    });
}

static X509Certificate2 LoadCertificate(TlsOptions tls)
{
    if (!string.IsNullOrWhiteSpace(tls.CertificatePath))
    {
        if (!File.Exists(tls.CertificatePath))
        {
            throw new InvalidOperationException("TLS certificate file not found: " + tls.CertificatePath);
        }

        return string.IsNullOrEmpty(tls.CertificatePassword)
            ? X509CertificateLoader.LoadPkcs12FromFile(tls.CertificatePath, null)
            : X509CertificateLoader.LoadPkcs12FromFile(tls.CertificatePath, tls.CertificatePassword);
    }

    if (string.IsNullOrWhiteSpace(tls.SubjectDistinguishedName))
    {
        throw new InvalidOperationException(
            "Transport:Tls:SubjectDistinguishedName (or CertificatePath) must be configured when Transport:Mode is Tls.");
    }

    var location = Enum.Parse<StoreLocation>(tls.StoreLocation, ignoreCase: true);
    using var store = new X509Store(tls.StoreName, location);
    store.Open(OpenFlags.ReadOnly);

    var matches = store.Certificates.Find(
        X509FindType.FindBySubjectDistinguishedName,
        tls.SubjectDistinguishedName,
        validOnly: false);

    X509Certificate2? best = null;
    foreach (var candidate in matches)
    {
        if (best is null || candidate.NotAfter > best.NotAfter)
        {
            best = candidate;
        }
    }

    return best ?? throw new InvalidOperationException(
        "No certificate matching '" + tls.SubjectDistinguishedName + "' was found in " + location + "\\" + tls.StoreName + ".");
}

static void ConfigureServices(WebApplicationBuilder builder)
{
    var services = builder.Services;
    var configuration = builder.Configuration;

    var connectionString = configuration.GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException("ConnectionStrings:Default is required.");
    }

    services.AddDbContextFactory<BackgammonDbContext>(options => options.UseSqlite(connectionString));
    services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<BackgammonDbContext>>().CreateDbContext());

    services.AddSingleton<IClock, SystemClock>();
    services.AddSingleton<IDiceRoller, CryptoDiceRoller>();
    services.AddSingleton<IGameRules>(sp => CreateGameRules(sp));
    services.AddSingleton<IBotBrain>(sp => CreateBotBrain(sp));
    services.AddSingleton<ICubeAdvisor>(sp => CreateCubeAdvisor(sp));

    services.AddSingleton<DeviceIdHasher>();
    services.AddSingleton<DisplayNameValidator>();
    services.AddSingleton<TokenService>();
    services.AddScoped<PlayerService>();

    services.AddSingleton<MatchRepository>();
    services.AddSingleton<MatchGroupRegistry>();
    services.AddSingleton<IMatchNotifier, GroupMatchNotifier>();
    services.AddSingleton<MatchSessionRegistry>();
    services.AddSingleton<ConnectionRegistry>();
    services.AddSingleton<QuickChatRateLimiter>();
    services.AddSingleton(sp =>
    {
        var limits = sp.GetRequiredService<IOptions<LimitsOptions>>().Value;
        return new TokenBucketRateLimiter(limits.CallsPerSecond, limits.Burst);
    });

    services.AddSingleton<MatchmakingService>();
    services.AddHostedService(sp => sp.GetRequiredService<MatchmakingService>());
    services.AddHostedService<MatchRestoreService>();

    // ---- Stage 2: chat ---------------------------------------------------
    services.AddSingleton<IContentFilter>(sp =>
    {
        var filterOptions = sp.GetRequiredService<IOptions<ChatOptions>>().Value.Filter;
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("ContentFilter");

        if (string.Equals(filterOptions.Provider, "Placeholder", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "Content filter provider is 'Placeholder'. It is not a real profanity filter; " +
                "do not ship this configuration to production.");
            return new PlaceholderContentFilter();
        }

        if (!string.Equals(filterOptions.Provider, "Profanity", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Unknown Chat:Filter:Provider '{filterOptions.Provider}'. Use 'Profanity' or 'Placeholder'.");
        }

        var filter = new ProfanityContentFilter(
            ProfanityTermList.Default,
            filterOptions.AdditionalTerms,
            filterOptions.Whitelist);

        logger.LogInformation(
            "Content filter '{Name}' active with {TermCount} terms ({Additional} configured, {Whitelisted} whitelisted).",
            filter.Name,
            filter.TermCount,
            filterOptions.AdditionalTerms?.Length ?? 0,
            filterOptions.Whitelist?.Length ?? 0);

        return filter;
    });
    services.AddSingleton<ChatGroupRegistry>();
    services.AddSingleton<ChatRateLimiter>();
    services.AddSingleton<ChatWritePipeline>();
    services.AddScoped<ChatService>();
    services.AddHostedService<ChatRoomSeeder>();
    services.AddHostedService<ChatRetentionService>();

    // ---- Stage 2: social -------------------------------------------------
    services.AddSingleton<SocialGroupRegistry>();
    services.AddSingleton<PresenceService>();
    services.AddScoped<SocialService>();
    services.AddScoped<ReportService>();

    // ---- Stage 2: spectator ----------------------------------------------
    services.AddSingleton<SpectatorGroupRegistry>();
    services.AddSingleton<SpectatorBroadcastService>();
    services.AddSingleton<SpectatorService>();

    // ---- Stage 2: leaderboard --------------------------------------------
    services.AddScoped<SeasonService>();
    services.AddScoped<LeaderboardService>();
    services.AddHostedService<LeaderboardSnapshotService>();

    var authOptions = configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
    var tokenService = new TokenService(Options.Create(authOptions));

    services
        .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = tokenService.CreateValidationParameters();
            options.RequireHttpsMetadata = false;
            options.MapInboundClaims = false;
        });

    services.AddAuthorization();

    services.AddMagicOnion(options =>
    {
        // MagicOnion only inspects method-level attributes when it builds a streaming hub
        // handler, so the error filters must be registered globally to apply to every method.
        options.GlobalStreamingHubFilters.Add<GameErrorFilterAttribute>();
        options.GlobalFilters.Add<ServiceErrorFilterAttribute>();
    });
}

static void ConfigurePipeline(WebApplication app)
{
    var transport = app.Services.GetRequiredService<IOptions<TransportOptions>>().Value;

    app.MapWhen(
        context => context.Connection.LocalPort == transport.HealthPort,
        branch => branch.Run(WriteHealthAsync));

    var transportLogger = app.Services
        .GetRequiredService<ILoggerFactory>()
        .CreateLogger("Backgammon.Server.Transport");

    app.Use((context, next) => TransportDiagnostics.InvokeAsync(context, next, transportLogger));

    app.UseSerilogRequestLogging();
    app.UseRouting();
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapMagicOnionService();
}

static async Task WriteHealthAsync(HttpContext context)
{
    var registry = context.RequestServices.GetRequiredService<MatchSessionRegistry>();
    var payload = new
    {
        status = "ok",
        activeMatches = registry.ActiveMatchCount,
        serverTimeUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    };

    context.Response.StatusCode = StatusCodes.Status200OK;
    context.Response.ContentType = "application/json";
    await context.Response.WriteAsync(JsonSerializer.Serialize(payload)).ConfigureAwait(false);
}

static void ValidateContentFilter(WebApplication app)
{
    // Resolve eagerly so a misconfigured Chat:Filter:Provider fails at startup instead of on
    // the first chat message, and so the active term count is always in the log.
    _ = app.Services.GetRequiredService<IContentFilter>();
}

static void ValidateRules(WebApplication app)
{
    // Resolve eagerly so a misconfigured Rules:Provider fails at startup instead of on the
    // first match, and so the active rule set and bot are always in the log.
    _ = app.Services.GetRequiredService<IGameRules>();
    _ = app.Services.GetRequiredService<IBotBrain>();
    _ = app.Services.GetRequiredService<ICubeAdvisor>();
}

static IGameRules CreateGameRules(IServiceProvider services)
{
    var options = services.GetRequiredService<IOptions<RulesOptions>>().Value;
    var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("GameRules");

    if (string.Equals(options.Provider, TavlaAiRulesProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
    {
        if (!TavlaAiRulesProvider.IsAvailable)
        {
            throw new InvalidOperationException(
                "Rules:Provider is 'TavlaAI' but " + TavlaAiRulesProvider.UnavailableMessage);
        }

        var rules = TavlaAiRulesProvider.CreateRules();
        logger.LogInformation("Game rules '{Name}' active (provider TavlaAI).", rules.Name);
        return rules;
    }

    if (string.Equals(options.Provider, "Placeholder", StringComparison.OrdinalIgnoreCase))
    {
        logger.LogWarning(
            "Game rules provider is 'Placeholder'. It is not real backgammon; " +
            "do not ship this configuration to production.");
        return new PlaceholderGameRules();
    }

    throw new InvalidOperationException(
        $"Unknown Rules:Provider '{options.Provider}'. Use 'TavlaAI' or 'Placeholder'.");
}

static IBotBrain CreateBotBrain(IServiceProvider services)
{
    var options = services.GetRequiredService<IOptions<RulesOptions>>().Value;
    var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("BotBrain");

    if (string.Equals(options.Provider, TavlaAiRulesProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
    {
        if (!TavlaAiRulesProvider.IsAvailable)
        {
            throw new InvalidOperationException(
                "Rules:Provider is 'TavlaAI' but " + TavlaAiRulesProvider.UnavailableMessage);
        }

        var bot = TavlaAiRulesProvider.CreateBot(
            ResolveContentPath(services, options.ModelPath),
            ResolveContentPath(services, options.BearoffPath),
            out var fallbackReason);

        if (fallbackReason != null)
        {
            logger.LogWarning(
                "Bot brain '{Name}' active (provider TavlaAI) but the neural network is NOT in use: {Reason} " +
                "The online opponent will play differently from the offline client.",
                bot.Name, fallbackReason);
        }
        else
        {
            logger.LogInformation("Bot brain '{Name}' active (provider TavlaAI, ONNX search).", bot.Name);
        }

        return bot;
    }

    if (string.Equals(options.Provider, "Placeholder", StringComparison.OrdinalIgnoreCase))
    {
        return new PlaceholderBotBrain();
    }

    throw new InvalidOperationException(
        $"Unknown Rules:Provider '{options.Provider}'. Use 'TavlaAI' or 'Placeholder'.");
}

static ICubeAdvisor CreateCubeAdvisor(IServiceProvider services)
{
    var options = services.GetRequiredService<IOptions<RulesOptions>>().Value;
    var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("CubeAdvisor");

    if (string.Equals(options.Provider, TavlaAiRulesProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
    {
        if (!TavlaAiRulesProvider.IsAvailable)
        {
            throw new InvalidOperationException(
                "Rules:Provider is 'TavlaAI' but " + TavlaAiRulesProvider.UnavailableMessage);
        }

        var advisor = TavlaAiRulesProvider.CreateCubeAdvisor(
            ResolveContentPath(services, options.CubeModelPath),
            out var fallbackReason);

        if (fallbackReason != null)
        {
            logger.LogWarning(
                "Cube adviser '{Name}' active but the neural network is NOT in use: {Reason} " +
                "Cube decisions will use the pip heuristic.",
                advisor.Name, fallbackReason);
        }
        else
        {
            logger.LogInformation("Cube adviser '{Name}' active (provider TavlaAI, ONNX cube net).", advisor.Name);
        }

        return advisor;
    }

    if (string.Equals(options.Provider, "Placeholder", StringComparison.OrdinalIgnoreCase))
    {
        return new HeuristicCubeAdvisor();
    }

    throw new InvalidOperationException(
        $"Unknown Rules:Provider '{options.Provider}'. Use 'TavlaAI' or 'Placeholder'.");
}

static string? ResolveContentPath(IServiceProvider services, string? path)
{    if (string.IsNullOrWhiteSpace(path))
    {
        return null;
    }

    if (System.IO.Path.IsPathRooted(path))
    {
        return path;
    }

    var environment = services.GetRequiredService<IHostEnvironment>();
    return System.IO.Path.Combine(environment.ContentRootPath, path);
}

static void InitializeDatabase(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BackgammonDbContext>>();
    var databaseOptions = scope.ServiceProvider.GetRequiredService<IOptions<DatabaseOptions>>().Value;
    using var db = factory.CreateDbContext();

    if (databaseOptions.AutoMigrate)
    {
        db.Database.Migrate();
    }
    else
    {
        var pending = db.Database.GetPendingMigrations().ToList();
        if (pending.Count > 0)
        {
            var message =
                "The database schema is out of date. Pending migrations: " + string.Join(", ", pending) +
                ". Run 'dotnet ef database update --project src\\Backgammon.Server' (RUNBOOK §12).";

            if (databaseOptions.FailOnPendingMigrations)
            {
                throw new InvalidOperationException(message);
            }

            Log.Warning("{Message}", message);
        }
    }

    // SQLite defaults to the rollback journal, which serialises every commit behind an
    // fsync. With one writer per active match that turns into seconds of latency, so the
    // database runs in WAL mode (persisted in the file) with a generous busy timeout.
    db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    db.Database.ExecuteSqlRaw("PRAGMA synchronous=NORMAL;");
    db.Database.ExecuteSqlRaw("PRAGMA busy_timeout=15000;");
}

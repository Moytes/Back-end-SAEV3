using Dapper;
using Data;
using Hubs;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Repositories;
using Repositories.IRepositories;
using Scalar.AspNetCore;
using Services;
using Services.IServices;
using System.Data;
using System.Text;
using Utilities.Filters;
using Utilities.Middleware;

var builder = WebApplication.CreateBuilder(args);

// Dapper no reconoce DateOnly/TimeOnly de forma nativa; sin esto, cualquier consulta con
// esas columnas (StudentReportPdfService, etc.) truena con "Object must implement IConvertible".
Utilities.Data.DapperDateTypeHandlers.Register();

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

// ====================================================================
// CONFIGURACIÓN DE BASE DE DATOS
// ====================================================================

var connectionString = builder.Configuration.GetConnectionString("SupabaseConnection")
    ?? builder.Configuration.GetConnectionString("DefaultConnection")
    ?? builder.Configuration["SupabaseConnection"]
    ?? builder.Configuration["DefaultConnection"]
    ?? builder.Configuration["ConnectionStrings__SupabaseConnection"]
    ?? builder.Configuration["ConnectionStrings__DefaultConnection"]
    ?? builder.Configuration["POSTGRESQLCONNSTR_SupabaseConnection"]
    ?? builder.Configuration["CUSTOMCONNSTR_SupabaseConnection"]
    ?? "Host=aws-1-us-west-2.pooler.supabase.com;Port=5432;Database=postgres;Username=postgres.npcyaeinnmbnxmrkysui;Password='Moises12#$\"!$';SSL Mode=Require;Trust Server Certificate=true";
connectionString = BuildPostgresConnectionString(connectionString);

var keysPath = Path.Combine(builder.Environment.ContentRootPath, ".keys");
if (!Directory.Exists(keysPath)) Directory.CreateDirectory(keysPath);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(keysPath))
    .SetApplicationName("SIAE-SAEV3");

builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseNpgsql(connectionString, npgsqlOptions =>
    {
        npgsqlOptions.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null);
        npgsqlOptions.CommandTimeout(120);
    });
    options.UseSnakeCaseNamingConvention();
});

DefaultTypeMap.MatchNamesWithUnderscores = true;

builder.Services.AddScoped<IDbConnection>(sp =>
    new NpgsqlConnection(connectionString));

// ====================================================================
// CONFIGURACIÓN DE CORS (Acceso total a cualquier origen y petición)
// ====================================================================

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngularDev", policy =>
    {
        policy.SetIsOriginAllowed(_ => true)
            .AllowAnyMethod()
            .AllowAnyHeader()
            .AllowCredentials();
    });
});

// ====================================================================
// SERVICIOS Y REPOSITORIOS
// ====================================================================

builder.Services.AddScoped<IPasswordHashService, PasswordHashService>();
builder.Services.AddScoped<IJWTService, JWTService>();
builder.Services.AddScoped<IStudentReportPdfService, StudentReportPdfService>();
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();
builder.Services.AddScoped<IPasswordResetService, PasswordResetService>();

QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

builder.Services.AddScoped<IUserRepositorie, UserRepositorie>();
builder.Services.AddScoped<IAdminCatalogRepositorie, AdminCatalogRepositorie>();
builder.Services.AddScoped<IStudentRepositorie, StudentRepositorie>();
builder.Services.AddScoped<IStudentSupportRepositorie, StudentSupportRepositorie>();
builder.Services.AddScoped<IChatRepositorie, ChatRepositorie>();

builder.Services.AddSignalR();
builder.Services.AddScoped<FamilyFeedbackService>();
builder.Services.AddScoped<ChatNotifier>();
builder.Services.Configure<NotificationDeliveryOptions>(builder.Configuration.GetSection("Notifications"));
builder.Services.AddHostedService<NotificationEmailWorker>();

// ====================================================================
// CONFIGURACIÓN JWT
// ====================================================================

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "SIAE-Backend";
        var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "SIAE-Frontend";
        var jwtSecretKey = builder.Configuration["Jwt:SecretKey"] ?? "SuperSecretKeyForSIAEBackendAuthentication2026!#";

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtIssuer,
            ValidAudience = jwtAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecretKey))
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var token = context.Request.Headers["Authorization"]
                    .FirstOrDefault()?.Split(" ").Last();

                if (string.IsNullOrEmpty(token))
                    token = context.Request.Cookies["jwt"];

                // Los WebSockets del navegador no pueden mandar headers: SignalR envía el
                // JWT como ?access_token=, que solo se acepta en la ruta del hub.
                if (string.IsNullOrEmpty(token) && (context.HttpContext.Request.Path.StartsWithSegments(ChatHub.Path) || context.HttpContext.Request.Path.StartsWithSegments(NotificationsHub.Path)))
                    token = context.Request.Query["access_token"];

                if (!string.IsNullOrEmpty(token))
                    context.Token = token;

                return Task.CompletedTask;
            }
        };
    });

// ====================================================================
// OTROS SERVICIOS
// ====================================================================

builder.Services.AddControllers(options =>
{
    options.Filters.Add<JSchemaResultFilter>();
});

builder.Services.AddOpenApi();
builder.Services.AddEndpointsApiExplorer();

var app = builder.Build();

app.UseCors("AllowAngularDev");
app.UseMiddleware<GlobalExceptionMiddleware>();

// ====================================================================
// APLICAR MIGRACIONES AUTOMÁTICAMENTE AL INICIAR
// ====================================================================

if (builder.Configuration.GetValue("Database:ApplyMigrationsOnStartup", builder.Environment.IsDevelopment()))
{
try
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    dbContext.Database.Migrate();
    app.Logger.LogInformation("Database migrations applied successfully.");
}
catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
{
    app.Logger.LogError(ex, "No se pudieron aplicar migraciones al iniciar. La API seguirá levantando; revisa conexión a PostgreSQL.");
}
}

// ====================================================================
// CONFIGURACIÓN DEL PIPELINE HTTP
// ====================================================================

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(options =>
    {
        options
            .WithTitle("SIAE API - Microservicio Gestión de Usuarios")
            .WithTheme(ScalarTheme.Purple)
            .WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient);
    });
}
else
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHub<ChatHub>(ChatHub.Path);
app.MapHub<NotificationsHub>(NotificationsHub.Path);

app.MapGet("/", () => app.Environment.IsDevelopment()
        ? Results.Redirect("/scalar/v1")
        : Results.Ok(new { service = "SIAE-SAEV3", status = "running" }))
    .ExcludeFromDescription();

app.MapGet("/health", () => Results.Ok(new
{
    service = "SIAE-SAEV3",
    status = "ok",
    utc = DateTime.UtcNow
}));

app.MapGet("/health/database", async (AppDbContext dbContext) =>
{
    try
    {
        await dbContext.Database.OpenConnectionAsync();
        await dbContext.Database.CloseConnectionAsync();
        return Results.Ok(new { status = "ok", database = "connected" });
    }
    catch (Exception ex)
    {
        return Results.Json(
            new { status = "unavailable", database = "disconnected", error = ex.GetBaseException().Message },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.Run();

static string BuildPostgresConnectionString(string rawConnectionString)
{
    var builder = new NpgsqlConnectionStringBuilder(rawConnectionString)
    {
        Timeout = 30,
        CommandTimeout = 120,
        KeepAlive = 30,
        Pooling = true,
        MinPoolSize = 0,
        MaxPoolSize = 20,
        ConnectionIdleLifetime = 30,
        ConnectionPruningInterval = 10,
        IncludeErrorDetail = true
    };

    return builder.ConnectionString;
}

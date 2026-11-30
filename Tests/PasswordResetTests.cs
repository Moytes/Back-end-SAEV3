using Dapper;
using Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Models.DB;
using Models.Dto;
using Models.Request;
using Npgsql;
using Repositories.IRepositories;
using Services;
using Services.IServices;
using System.Text.RegularExpressions;
using Utilities.Abstractions;

public sealed class PasswordResetTests : IAsyncLifetime
{
    private readonly string? admin = Environment.GetEnvironmentVariable("NOTIFICATION_TEST_PG");
    private readonly string database = "pwd_reset_test_" + Guid.NewGuid().ToString("N");
    private string connectionString = "";
    private readonly Guid userId = Guid.NewGuid();
    private const string UserEmail = "docente.avance@local.test";

    private sealed class StubEmailSender(bool shouldFail = false) : IEmailSender
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = [];

        public Task SendAsync(string toEmail, string toName, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            if (shouldFail) throw new InvalidOperationException("SMTP no configurado");
            Sent.Add((toEmail, subject, htmlBody));
            return Task.CompletedTask;
        }
    }

    private sealed class StubUserRepository(User activeUser) : IUserRepositorie
    {
        public User StoredUser { get; } = activeUser;

        public Task<User?> GetUserByEmail(string email) =>
            Task.FromResult(string.Equals(email, StoredUser.Email, StringComparison.OrdinalIgnoreCase) ? StoredUser : null);

        public Task<Result<bool>> UpdatePassword(Guid id, string passwordHash, string passwordSalt)
        {
            if (id != StoredUser.Id)
                return Task.FromResult(Result<bool>.Failure(new Error("NOT_FOUND", "No existe")));
            StoredUser.PasswordHash = passwordHash;
            StoredUser.PasswordSalt = passwordSalt;
            return Task.FromResult(Result<bool>.Success(true));
        }

        public Task<Result<Guid>> CreateUser(AddUserRequest request, string passwordSalt, string passwordHash) => throw new NotImplementedException();
        public Task<User?> GetUserById(Guid userId) => throw new NotImplementedException();
        public Task<IEnumerable<UserListItemDto>> GetUsers(int? roleId, int? schoolZoneId, int? schoolId) => throw new NotImplementedException();
        public Task<Result<bool>> UpdateUser(Guid userId, UpdateUserRequest request) => throw new NotImplementedException();
        public Task<bool> UserExists(Guid userId) => throw new NotImplementedException();
        public Task<bool> EmailExists(string email, Guid? excludeUserId = null) => throw new NotImplementedException();
        public Task<Result<int>> AssignUserToGroup(Guid userId, AssignUserGroupRequest request) => throw new NotImplementedException();
        public Task<Result<bool>> RemoveUserFromGroup(int groupId, Guid userId) => throw new NotImplementedException();
        public Task<Result<int>> AssignUserToSchool(Guid userId, AssignSupervisorSchoolRequest request) => throw new NotImplementedException();
        Task<Result<int>> IUserRepositorie.AssignUserToSchool(Guid userId, AssignUserSchoolRequest request) => throw new NotImplementedException();
        public Task<Result<int>> AssignSupervisorToSchool(Guid userId, AssignSupervisorSchoolRequest request) => throw new NotImplementedException();
        public Task<IEnumerable<int>> GetUserSchools(Guid userId) => throw new NotImplementedException();
        public Task<IEnumerable<UserListItemDto>> GetDocentesBySchool(int schoolId) => throw new NotImplementedException();
        public Task<IEnumerable<SchoolListItemDto>> GetSupervisorSchools(Guid supervisorId) => throw new NotImplementedException();
        public Task<IEnumerable<UserListItemDto>> GetSupervisorStaff(Guid supervisorId, int? roleId, int? schoolId) => throw new NotImplementedException();
        public Task<Result<Guid>> CreateSupervisorStaff(Guid supervisorId, SupervisorCreateStaffRequest request, string passwordSalt, string passwordHash) => throw new NotImplementedException();
        public Task<Result<bool>> UpdateSupervisorStaff(Guid supervisorId, Guid staffId, SupervisorUpdateStaffRequest request) => throw new NotImplementedException();
    }

    public async Task InitializeAsync()
    {
        if (admin == null) return;
        await using var root = new NpgsqlConnection(admin);
        await root.OpenAsync();
        await root.ExecuteAsync($"CREATE DATABASE {database}");
        connectionString = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ToString();
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync("""
            CREATE TABLE "user" (
                id uuid PRIMARY KEY,
                email text NOT NULL
            );
            INSERT INTO "user" VALUES (@Id, @Email);
            CREATE TABLE password_reset_codes (
                id SERIAL PRIMARY KEY,
                user_id UUID NOT NULL REFERENCES "user"(id) ON DELETE CASCADE,
                code_hash TEXT NOT NULL,
                expires_at TIMESTAMPTZ NOT NULL,
                used_at TIMESTAMPTZ NULL,
                attempts INT NOT NULL DEFAULT 0,
                created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );
            """, new { Id = userId, Email = UserEmail });
    }

    public async Task DisposeAsync()
    {
        if (admin == null) return;
        NpgsqlConnection.ClearAllPools();
        await using var root = new NpgsqlConnection(admin);
        await root.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
    }

    private (PasswordResetService Service, AppDbContext Context, StubUserRepository Repo, StubEmailSender Email, PasswordHashService Hasher) Build(bool emailFails = false)
    {
        var hasher = new PasswordHashService();
        var initHash = hasher.HashPassword("Inicial123!", out var initSalt);
        var user = new User
        {
            Id = userId,
            Email = UserEmail,
            Name = "Docente",
            FatherLastName = "Prueba",
            Activo = true,
            PasswordHash = initHash,
            PasswordSalt = initSalt
        };
        var repo = new StubUserRepository(user);
        var email = new StubEmailSender(emailFails);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:SecretKey"] = "clave-pruebas-recuperacion-0123456789abcdef",
                ["PasswordReset:CodeExpirationMinutes"] = "10"
            })
            .Build();
        var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options);
        var svc = new PasswordResetService(ctx, repo, hasher, email, config, NullLogger<PasswordResetService>.Instance);
        return (svc, ctx, repo, email, hasher);
    }

    private static string ExtractCode(string htmlBody) =>
        Regex.Match(htmlBody, @"\b(\d{6})\b").Groups[1].Value;

    [NotificationPostgresFact]
    public async Task RequestCode_generates_hashed_code_and_enforces_cooldown_and_unknown_user()
    {
        var (svc, ctx, repo, email, _) = Build();
        await using var _ = ctx;

        await svc.RequestCode("desconocido@local.test");
        Assert.Empty(email.Sent);

        repo.StoredUser.Activo = false;
        await svc.RequestCode(UserEmail);
        Assert.Empty(email.Sent);

        repo.StoredUser.Activo = true;
        await svc.RequestCode(UserEmail);
        Assert.Single(email.Sent);
        var code = ExtractCode(email.Sent[0].Body);
        Assert.Equal(6, code.Length);

        // El hash guardado no expone el código en claro.
        var row = await ctx.PasswordResetCode.SingleAsync();
        Assert.NotEqual(code, row.CodeHash);

        // Reenvío inmediato dentro de 60s no genera un segundo correo.
        await svc.RequestCode(UserEmail);
        Assert.Single(email.Sent);
    }

    [NotificationPostgresFact]
    public async Task VerifyCode_locks_after_five_wrong_attempts_and_rejects_expired()
    {
        var (svc, ctx, _, email, _) = Build();
        await using var _ = ctx;

        await svc.RequestCode(UserEmail);
        var code = ExtractCode(email.Sent[0].Body);

        for (var i = 0; i < 5; i++)
            Assert.False(await svc.VerifyCode(UserEmail, "000000"));

        // Al 5.º intento fallido, incluso el código auténtico queda bloqueado.
        Assert.False(await svc.VerifyCode(UserEmail, code));

        // Código vencido también es rechazado.
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync("DELETE FROM password_reset_codes;");
        await conn.ExecuteAsync("""
            INSERT INTO password_reset_codes(user_id, code_hash, expires_at, created_at)
            VALUES (@U, 'hash', now() - interval '1 minute', now() - interval '11 minutes');
            """, new { U = userId });
        Assert.False(await svc.VerifyCode(UserEmail, code));
    }

    [NotificationPostgresFact]
    public async Task ResetPassword_updates_hash_invalidates_code_and_rejects_reuse()
    {
        var (svc, ctx, repo, email, hasher) = Build();
        await using var _ = ctx;

        await svc.RequestCode(UserEmail);
        var code = ExtractCode(email.Sent[0].Body);

        Assert.True(await svc.VerifyCode(UserEmail, code));
        Assert.True(await svc.ResetPassword(UserEmail, code, "NuevaClave2026!"));

        // La contraseña anterior ya no es válida y la nueva sí.
        Assert.False(hasher.VerifyPassword("Inicial123!", repo.StoredUser.PasswordHash, repo.StoredUser.PasswordSalt));
        Assert.True(hasher.VerifyPassword("NuevaClave2026!", repo.StoredUser.PasswordHash, repo.StoredUser.PasswordSalt));

        // Se envió correo de aviso de cambio.
        Assert.Equal(2, email.Sent.Count);

        // El mismo código ya no puede reutilizarse.
        Assert.False(await svc.VerifyCode(UserEmail, code));
        Assert.False(await svc.ResetPassword(UserEmail, code, "OtraClave999!"));
    }

    [NotificationPostgresFact]
    public async Task RequestCode_does_not_throw_when_smtp_fails()
    {
        var (svc, ctx, _, _, _) = Build(emailFails: true);
        await using var _ = ctx;

        await svc.RequestCode(UserEmail);
        Assert.Equal(1, await ctx.PasswordResetCode.CountAsync());
    }
}

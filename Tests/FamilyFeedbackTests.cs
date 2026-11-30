using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Services.IServices;
using System.Collections.Concurrent;
using System.Data;
using Models.Request;
using Npgsql;
using Services;
using SIAEV2.Migrations;

public sealed class NotificationPostgresFact : FactAttribute
{
    public NotificationPostgresFact()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NOTIFICATION_TEST_PG")))
            Skip = "Defina NOTIFICATION_TEST_PG para probar con PostgreSQL temporal.";
    }
}

public sealed class FamilyFeedbackTests : IAsyncLifetime
{
    private readonly string? admin = Environment.GetEnvironmentVariable("NOTIFICATION_TEST_PG");
    private readonly string database = "notify_test_" + Guid.NewGuid().ToString("N");
    private string connectionString = "";
    private readonly Guid specialist = Guid.NewGuid();
    private readonly Guid tutor = Guid.NewGuid();
    private readonly Guid outsider = Guid.NewGuid();
    private readonly Guid student = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        if (admin == null) return;
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        await using var root = new NpgsqlConnection(admin);
        await root.OpenAsync();
        await root.ExecuteAsync($"CREATE DATABASE {database}");
        connectionString = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ToString();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync("""
            CREATE TABLE role(id int PRIMARY KEY,clave text NOT NULL);
            CREATE TABLE "user"(id uuid PRIMARY KEY,name text,father_last_name text,email text,role_id int,activo bool);
            CREATE TABLE student(id uuid PRIMARY KEY,name text,father_last_name text,mother_last_name text);
            CREATE TABLE school_year(id int PRIMARY KEY,activo bool);
            CREATE TABLE "group"(id int PRIMARY KEY,school_id int);
            CREATE TABLE registration(student_id uuid,group_id int,school_year_id int);
            CREATE TABLE user_school(user_id uuid,school_id int,school_year_id int);
            CREATE TABLE tutor(user_id uuid,student_id uuid);
            CREATE TABLE notification(id serial PRIMARY KEY,title text,message text,type int,read bool,
                                      destination_url text,created_at timestamptz,user_id uuid REFERENCES "user"(id));
            INSERT INTO role VALUES (1,'ESPECIALISTA'),(2,'TUTOR');
            INSERT INTO "user" VALUES (@Specialist,'Especialista','Prueba','especialista@local.test',1,true),
                (@Tutor,'Tutor','Prueba','tutor@local.test',2,true),(@Outsider,'Otro','Prueba','otro@local.test',1,true);
            INSERT INTO student VALUES (@Student,'Alumno','Prueba',NULL);
            INSERT INTO school_year VALUES (1,true);
            INSERT INTO "group" VALUES (1,1);
            INSERT INTO registration VALUES (@Student,1,1);
            INSERT INTO user_school VALUES (@Specialist,1,1);
            INSERT INTO tutor VALUES (@Tutor,@Student);
            """, new { Specialist = specialist, Tutor = tutor, Outsider = outsider, Student = student });
        using var stream = typeof(AddFeedbackNotifications).Assembly
            .GetManifestResourceStream("SIAE-V2.Scripts.20261119090000_AddFeedbackNotifications.sql")!;
        using var reader = new StreamReader(stream);
        await connection.ExecuteAsync(await reader.ReadToEndAsync());
    }

    private SaveFamilyFeedbackRequest Draft() => new()
    {
        Title = "Participación", Body = "Observaciones educativas", RequestId = Guid.NewGuid()
    };

    [NotificationPostgresFact]
    public async Task Draft_does_not_notify_and_publication_is_atomic_and_idempotent()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var service = new FamilyFeedbackService(connection);
        var draft = Draft();
        var row = await service.Create(specialist, student, draft);
        Assert.Equal(row.Id, (await service.Create(specialist, student, draft)).Id);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification"));
        Assert.True(await service.CanWrite(specialist, student));
        Assert.False(await service.CanWrite(outsider, student));
        Assert.Null(await service.RecipientNotification(row.Id, tutor));
        var recipients = await service.Publish(row.Id, specialist, 1);
        Assert.Equal(new[] { tutor }, recipients);
        Assert.Empty(await service.Publish(row.Id, specialist, 1));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification_email_outbox"));
        Assert.NotNull(await service.RecipientNotification(row.Id, tutor));
        Assert.Null(await service.RecipientNotification(row.Id, outsider));
        var error = await Assert.ThrowsAsync<FamilyFeedbackException>(() => service.Update(row.Id, specialist, draft));
        Assert.Equal(409, error.Status);
    }

    [NotificationPostgresFact]
    public async Task Version_conflict_preserves_draft_and_original_text()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var service = new FamilyFeedbackService(connection);
        var draft = Draft();
        var row = await service.Create(specialist, student, draft);
        draft.Version = 1;
        draft.Body = "Texto actualizado";
        var updated = await service.Update(row.Id, specialist, draft);
        Assert.Equal(2, updated.Version);
        await Assert.ThrowsAsync<FamilyFeedbackException>(() => service.Update(row.Id, specialist, draft));
        await Assert.ThrowsAsync<FamilyFeedbackException>(() => service.Publish(row.Id, specialist, 1));
        Assert.Equal("Texto actualizado", (await service.Detail(row.Id))!.Body);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification"));
    }

    [NotificationPostgresFact]
    public async Task Missing_active_tutor_rolls_back_publication()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var service = new FamilyFeedbackService(connection);
        var row = await service.Create(specialist, student, Draft());
        await connection.ExecuteAsync("""UPDATE "user" SET activo=false WHERE id=@Tutor""", new { Tutor = tutor });
        var error = await Assert.ThrowsAsync<FamilyFeedbackException>(() => service.Publish(row.Id, specialist, 1));
        Assert.Equal(409, error.Status);
        Assert.Equal("BORRADOR", (await service.Detail(row.Id))!.Status);
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification_email_outbox"));
    }

    [NotificationPostgresFact]
    public async Task Concurrent_publish_creates_one_notification_and_email()
    {
        await using var a = new NpgsqlConnection(connectionString);
        await using var b = new NpgsqlConnection(connectionString);
        var first = new FamilyFeedbackService(a);
        var second = new FamilyFeedbackService(b);
        var row = await first.Create(specialist, student, Draft());
        var recipients = await Task.WhenAll(first.Publish(row.Id, specialist, 1), second.Publish(row.Id, specialist, 1));
        Assert.Single(recipients.SelectMany(ids => ids));
        Assert.Equal(1, await a.ExecuteScalarAsync<int>("SELECT count(*) FROM notification"));
        Assert.Equal(1, await a.ExecuteScalarAsync<int>("SELECT count(*) FROM notification_email_outbox"));
    }

    [NotificationPostgresFact]
    public async Task Unlinking_tutor_revokes_access_to_published_feedback()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var service = new FamilyFeedbackService(connection);
        var row = await service.Create(specialist, student, Draft());
        await service.Publish(row.Id, specialist, 1);
        await connection.ExecuteAsync("DELETE FROM tutor WHERE user_id=@Tutor", new { Tutor = tutor });
        Assert.Null(await service.RecipientNotification(row.Id, tutor));
    }

    private sealed class CaptureEmail : IEmailSender
    {
        public bool Fail { get; set; }
        public ConcurrentQueue<string> Messages { get; } = new();
        public async Task SendAsync(string toEmail, string toName, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new IOException("Fallo de transporte de prueba");
            await Task.Delay(50, cancellationToken);
            Messages.Enqueue(htmlBody);
        }
    }

    private ServiceProvider DeliveryProvider(CaptureEmail email) => new ServiceCollection()
        .AddScoped<IDbConnection>(_ => new NpgsqlConnection(connectionString))
        .AddScoped<IEmailSender>(_ => email)
        .BuildServiceProvider();

    private static NotificationEmailWorker Worker(ServiceProvider provider) => new(
        provider.GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new NotificationDeliveryOptions { EmailEnabled = true, PublicUrl = "https://siembra.example" }),
        NullLogger<NotificationEmailWorker>.Instance);

    private async Task WaitForStatus(string status)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await connection.ExecuteScalarAsync<bool>(
                "SELECT EXISTS(SELECT 1 FROM notification_email_outbox WHERE status=@Status)", new { Status = status }))
                return;
            await Task.Delay(50);
        }
        Assert.Fail("No se alcanzó el estado de entrega " + status);
    }

    [NotificationPostgresFact]
    public async Task Email_failure_is_retried_and_two_workers_claim_one_delivery()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var service = new FamilyFeedbackService(connection);
        var row = await service.Create(specialist, student, Draft());
        await service.Publish(row.Id, specialist, 1);

        var email = new CaptureEmail { Fail = true };
        using var provider = DeliveryProvider(email);
        using (var failedWorker = Worker(provider))
        {
            await failedWorker.StartAsync(default);
            for (var attempt = 0; attempt < 100; attempt++)
            {
                if (await connection.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT 1 FROM notification_email_outbox WHERE attempts=1 AND status='PENDIENTE')"))
                    break;
                await Task.Delay(50);
            }
            await failedWorker.StopAsync(default);
        }
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT attempts FROM notification_email_outbox"));
        Assert.Empty(email.Messages);
        email.Fail = false;
        await connection.ExecuteAsync("UPDATE notification_email_outbox SET next_attempt_at=now()");
        using var first = Worker(provider);
        using var second = Worker(provider);
        await Task.WhenAll(first.StartAsync(default), second.StartAsync(default));
        await WaitForStatus("ENVIADA");
        await Task.WhenAll(first.StopAsync(default), second.StopAsync(default));

        Assert.Single(email.Messages);
        Assert.Contains("https://siembra.example/retroalimentacion/" + row.Id, email.Messages.Single());
        Assert.DoesNotContain("Observaciones educativas", email.Messages.Single());
        Assert.Equal(2, await connection.ExecuteScalarAsync<int>("SELECT attempts FROM notification_email_outbox"));
    }

    [NotificationPostgresFact]
    public async Task Sixth_email_failure_is_retained_for_operator_review()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var service = new FamilyFeedbackService(connection);
        var row = await service.Create(specialist, student, Draft());
        await service.Publish(row.Id, specialist, 1);
        await connection.ExecuteAsync("UPDATE notification_email_outbox SET attempts=5");
        using var provider = DeliveryProvider(new CaptureEmail { Fail = true });
        using var worker = Worker(provider);
        await worker.StartAsync(default);
        await WaitForStatus("FALLIDA");
        await worker.StopAsync(default);
        Assert.Equal(6, await connection.ExecuteScalarAsync<int>("SELECT attempts FROM notification_email_outbox"));
        Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notification"));
    }

    [NotificationPostgresFact]
    public async Task Unlinked_tutor_cancels_email_without_sending()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var service = new FamilyFeedbackService(connection);
        var row = await service.Create(specialist, student, Draft());
        await service.Publish(row.Id, specialist, 1);
        await connection.ExecuteAsync("DELETE FROM tutor WHERE user_id=@Tutor", new { Tutor = tutor });
        var email = new CaptureEmail();
        using var provider = DeliveryProvider(email);
        using var worker = Worker(provider);
        await worker.StartAsync(default);
        await WaitForStatus("CANCELADA");
        await worker.StopAsync(default);
        Assert.Empty(email.Messages);
    }

    [NotificationPostgresFact]
    public async Task Expired_final_reservation_stops_retrying()
    {
        await using var connection = new NpgsqlConnection(connectionString);
        var service = new FamilyFeedbackService(connection);
        var row = await service.Create(specialist, student, Draft());
        await service.Publish(row.Id, specialist, 1);
        await connection.ExecuteAsync("""
            UPDATE notification_email_outbox SET status='ENVIANDO',attempts=6,
            lease_id=@LeaseId,locked_until=now()-interval '1 second'
            """, new { LeaseId = Guid.NewGuid() });
        var email = new CaptureEmail();
        using var provider = DeliveryProvider(email);
        using var worker = Worker(provider);
        await worker.StartAsync(default);
        await WaitForStatus("FALLIDA");
        await worker.StopAsync(default);
        Assert.Empty(email.Messages);
        Assert.Equal(6, await connection.ExecuteScalarAsync<int>("SELECT attempts FROM notification_email_outbox"));
    }

    public async Task DisposeAsync()
    {
        if (admin == null) return;
        NpgsqlConnection.ClearAllPools();
        await using var root = new NpgsqlConnection(admin);
        await root.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
    }
}

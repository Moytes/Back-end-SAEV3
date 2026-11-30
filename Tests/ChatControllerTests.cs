using Controllers;
using Dapper;
using Data;
using Hubs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Models.DB;
using Models.Dto;
using Models.Request;
using Npgsql;
using Repositories;
using Services;
using System.Security.Claims;

public sealed class ChatControllerTests : IAsyncLifetime
{
    private readonly string? admin = Environment.GetEnvironmentVariable("NOTIFICATION_TEST_PG");
    private readonly string database = "chat_ctrl_test_" + Guid.NewGuid().ToString("N");
    private string connectionString = "";

    private readonly Guid docente = Guid.NewGuid();
    private readonly Guid especialista = Guid.NewGuid();
    private readonly Guid tutor = Guid.NewGuid();
    private readonly Guid outsider = Guid.NewGuid();
    private readonly Guid student = Guid.NewGuid();

    private sealed class StubHub<THub> : IHubContext<THub> where THub : Hub
    {
        public List<(IReadOnlyList<string> Groups, string Method, object? Arg)> Calls { get; } = [];
        public IHubClients Clients => new StubClients(Calls);
        public IGroupManager Groups => throw new NotImplementedException();

        private sealed class StubClients(List<(IReadOnlyList<string> Groups, string Method, object? Arg)> calls) : IHubClients
        {
            public IClientProxy Group(string groupName) => new StubProxy([groupName], calls);
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => new StubProxy(groupNames, calls);
            public IClientProxy All => throw new NotImplementedException();
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();
            public IClientProxy Client(string connectionId) => throw new NotImplementedException();
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotImplementedException();
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();
            public IClientProxy User(string userId) => throw new NotImplementedException();
            public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotImplementedException();
        }

        private sealed class StubProxy(IReadOnlyList<string> groups, List<(IReadOnlyList<string> Groups, string Method, object? Arg)> calls) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                calls.Add((groups, method, args.FirstOrDefault()));
                return Task.CompletedTask;
            }
        }
    }

    public async Task InitializeAsync()
    {
        if (admin == null) return;
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        await using var root = new NpgsqlConnection(admin);
        await root.OpenAsync();
        await root.ExecuteAsync($"CREATE DATABASE {database}");
        connectionString = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ToString();
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync("""CREATE EXTENSION IF NOT EXISTS "uuid-ossp";""");
        await using (var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options))
        {
            await ctx.Database.EnsureCreatedAsync();
        }
        await conn.ExecuteAsync("""
            INSERT INTO education_level(id, clave, nombre, orden, activo) VALUES (1, 'PRI', 'Primaria', 1, true) ON CONFLICT DO NOTHING;
            INSERT INTO role(id, clave, nombre) VALUES (5,'ESPECIALISTA','Especialista'),(8,'DOCENTE','Docente'),(9,'TUTOR','Tutor') ON CONFLICT DO NOTHING;
            INSERT INTO school_year(id, name, start_date, end_date, activo) VALUES (1, '2026-2027', '2026-08-01', '2027-07-15', true) ON CONFLICT DO NOTHING;
            INSERT INTO school(id, name, cct, turn, activa, created_at, updated_at, education_level_id) VALUES (1, 'Escuela Uno', '22X', 1, true, now(), now(), 1) ON CONFLICT DO NOTHING;
            INSERT INTO grade(id, numero, nombre, education_level_id) VALUES (1, 1, '1°', 1) ON CONFLICT DO NOTHING;
            INSERT INTO "group"(id, section, school_id, grade_id, school_year_id) VALUES (10, 'A', 1, 1, 1) ON CONFLICT DO NOTHING;
            INSERT INTO "user"(id, email, password_hash, password_salt, name, father_last_name, activo, role_id, especialidad, created_at, updated_at) VALUES
                (@Docente, 'doc@local.test', 'h', 's', 'Docente', 'Uno', true, 8, null, now(), now()),
                (@Especialista, 'esp@local.test', 'h', 's', 'Especialista', 'Uno', true, 5, 'APRENDIZAJE', now(), now()),
                (@Tutor, 'fam@local.test', 'h', 's', 'Familia', 'Uno', true, 9, null, now(), now()),
                (@Outsider, 'out@local.test', 'h', 's', 'Externo', 'Dos', true, 8, null, now(), now());
            INSERT INTO student(id, name, father_last_name, sexo, birth_date, activo, created_at, updated_at, school_id)
            VALUES (@Student, 'Lucía', 'Prueba', 1, '2018-01-01', true, now(), now(), 1);
            INSERT INTO registration(student_id, group_id, school_year_id, ingress_date, is_new, is_tracking) VALUES (@Student, 10, 1, '2026-08-15', true, false);
            INSERT INTO user_group(user_id, group_id, school_year_id, es_titular) VALUES (@Docente, 10, 1, true);
            INSERT INTO user_school(user_id, school_id, school_year_id) VALUES (@Especialista, 1, 1);
            INSERT INTO tutor(user_id, student_id, complete_name) VALUES (@Tutor, @Student, 'Familia Uno');
            """, new { Docente = docente, Especialista = especialista, Tutor = tutor, Outsider = outsider, Student = student });
    }

    public async Task DisposeAsync()
    {
        if (admin == null) return;
        NpgsqlConnection.ClearAllPools();
        await using var root = new NpgsqlConnection(admin);
        await root.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
    }

    private (ChatController Ctrl, AppDbContext Ctx, NpgsqlConnection Conn, StubHub<ChatHub> ChatHubStub, StubHub<NotificationsHub> NotifyHubStub)
        BuildController(Guid userId, string role)
    {
        var ctx = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options);
        var conn = new NpgsqlConnection(connectionString);
        var chatHub = new StubHub<ChatHub>();
        var notifyHub = new StubHub<NotificationsHub>();
        var notifier = new ChatNotifier(conn, notifyHub, NullLogger<ChatNotifier>.Instance);
        var ctrl = new ChatController(new ChatRepositorie(ctx), chatHub, notifier)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                        new Claim(ClaimTypes.Role, role)
                    ], "Test"))
                }
            }
        };
        return (ctrl, ctx, conn, chatHub, notifyHub);
    }

    [NotificationPostgresFact]
    public async Task OpenChannel_permits_valid_contacts_forbids_outsider_and_reuses_channel()
    {
        var (docCtrl, ctx1, conn1, _, _) = BuildController(docente, "DOCENTE");
        await using var _1 = ctx1; await using var _2 = conn1;

        // Prohibido abrir canal con usuario sin relación válida sobre el alumno.
        var forbidden = await docCtrl.OpenChannel(new OpenChatChannelRequest { StudentId = student, UserId = outsider });
        var obj = Assert.IsType<ObjectResult>(forbidden);
        Assert.Equal(403, obj.StatusCode);

        // Docente abre canal con especialista de la escuela; reabrir devuelve el mismo canal.
        var ok1 = Assert.IsType<OkObjectResult>(await docCtrl.OpenChannel(new OpenChatChannelRequest { StudentId = student, UserId = especialista }));
        var ch1 = Assert.IsType<ChatChannelDto>(ok1.Value);
        var ok2 = Assert.IsType<OkObjectResult>(await docCtrl.OpenChannel(new OpenChatChannelRequest { StudentId = student, UserId = especialista }));
        var ch2 = Assert.IsType<ChatChannelDto>(ok2.Value);
        Assert.Equal(ch1.Id, ch2.Id);
        Assert.Equal(ChatChannelKind.DocenteEspecialista, ch1.Kind);

        // También puede abrir canal con el tutor del alumno.
        var fam = Assert.IsType<OkObjectResult>(await docCtrl.OpenChannel(new OpenChatChannelRequest { StudentId = student, UserId = tutor }));
        var chFam = Assert.IsType<ChatChannelDto>(fam.Value);
        Assert.Equal(ChatChannelKind.FamiliaDocente, chFam.Kind);
    }

    [NotificationPostgresFact]
    public async Task SendMessage_persists_pushes_signalr_to_both_participants_notifies_and_isolates_outsiders()
    {
        var (docCtrl, ctx1, conn1, chatHub, notifyHub) = BuildController(docente, "DOCENTE");
        await using var _1 = ctx1; await using var _2 = conn1;

        var ch = (ChatChannelDto)Assert.IsType<OkObjectResult>(
            await docCtrl.OpenChannel(new OpenChatChannelRequest { StudentId = student, UserId = especialista })).Value!;

        // Rechaza mensaje vacío / solo espacios.
        Assert.IsType<BadRequestObjectResult>(await docCtrl.SendMessage(ch.Id, new SendChatMessageRequest { Text = "   " }));

        // Envía mensaje válido (se recorta).
        var sentRes = Assert.IsType<OkObjectResult>(await docCtrl.SendMessage(ch.Id, new SendChatMessageRequest { Text = "  Avance en lectura  " }));
        var msg = Assert.IsType<ChatMessageDto>(sentRes.Value);
        Assert.Equal("Avance en lectura", msg.Text);

        // SignalR entrega a ambos participantes del canal y notifica en campana al destinatario.
        Assert.Single(chatHub.Calls);
        Assert.Contains(ChatHub.UserGroup(docente), chatHub.Calls[0].Groups);
        Assert.Contains(ChatHub.UserGroup(especialista), chatHub.Calls[0].Groups);
        Assert.Equal(ChatHub.MessageEvent, chatHub.Calls[0].Method);

        Assert.Single(notifyHub.Calls);
        Assert.Contains(NotificationsHub.UserGroup(especialista), notifyHub.Calls[0].Groups);

        // Un tercero ajeno al canal recibe 404 al consultar o escribir.
        var (outCtrl, ctx2, conn2, _, _) = BuildController(outsider, "DOCENTE");
        await using var _3 = ctx2; await using var _4 = conn2;
        Assert.IsType<NotFoundObjectResult>(await outCtrl.GetMessages(ch.Id));
        Assert.IsType<NotFoundObjectResult>(await outCtrl.SendMessage(ch.Id, new SendChatMessageRequest { Text = "Intruso" }));
        Assert.IsType<NotFoundObjectResult>(await outCtrl.MarkAsRead(ch.Id));
    }

    [NotificationPostgresFact]
    public async Task GetMessages_paginates_chronologically_and_MarkAsRead_clears_unread_count()
    {
        var (docCtrl, ctx1, conn1, _, _) = BuildController(docente, "DOCENTE");
        var (espCtrl, ctx2, conn2, _, _) = BuildController(especialista, "ESPECIALISTA");
        await using var _1 = ctx1; await using var _2 = conn1;
        await using var _3 = ctx2; await using var _4 = conn2;

        var ch = (ChatChannelDto)Assert.IsType<OkObjectResult>(
            await docCtrl.OpenChannel(new OpenChatChannelRequest { StudentId = student, UserId = especialista })).Value!;

        var m1 = (ChatMessageDto)Assert.IsType<OkObjectResult>(await docCtrl.SendMessage(ch.Id, new SendChatMessageRequest { Text = "Primero" })).Value!;
        var m2 = (ChatMessageDto)Assert.IsType<OkObjectResult>(await docCtrl.SendMessage(ch.Id, new SendChatMessageRequest { Text = "Segundo" })).Value!;
        var m3 = (ChatMessageDto)Assert.IsType<OkObjectResult>(await docCtrl.SendMessage(ch.Id, new SendChatMessageRequest { Text = "Tercero" })).Value!;

        // Especialista ve 3 mensajes sin leer en su listado.
        var channelsBefore = (IReadOnlyList<ChatChannelDto>)Assert.IsType<OkObjectResult>(await espCtrl.GetChannels()).Value!;
        Assert.Equal(3, channelsBefore.Single(c => c.Id == ch.Id).UnreadCount);

        // Paginación hacia atrás con beforeId.
        var older = (IReadOnlyList<ChatMessageDto>)Assert.IsType<OkObjectResult>(await espCtrl.GetMessages(ch.Id, beforeId: m3.Id, limit: 2)).Value!;
        Assert.Equal(new[] { m1.Id, m2.Id }, older.Select(m => m.Id).ToArray());

        // Marcar como leído deja unreadCount en 0.
        Assert.IsType<OkObjectResult>(await espCtrl.MarkAsRead(ch.Id));
        var channelsAfter = (IReadOnlyList<ChatChannelDto>)Assert.IsType<OkObjectResult>(await espCtrl.GetChannels()).Value!;
        Assert.Equal(0, channelsAfter.Single(c => c.Id == ch.Id).UnreadCount);
    }
}

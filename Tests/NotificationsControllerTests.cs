using Controllers;
using Dapper;
using Hubs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using System.Security.Claims;

public sealed class NotificationsControllerTests : IAsyncLifetime
{
    private readonly string? admin = Environment.GetEnvironmentVariable("NOTIFICATION_TEST_PG");
    private readonly string database = "ctrl_notify_" + Guid.NewGuid().ToString("N");
    private string connectionString = "";
    private readonly Guid userA = Guid.NewGuid();
    private readonly Guid userB = Guid.NewGuid();

    private sealed class StubHubContext(bool shouldThrow = false) : IHubContext<NotificationsHub>
    {
        public List<(string Group, string Method)> Calls { get; } = [];
        public IHubClients Clients => new StubHubClients(Calls, shouldThrow);
        public IGroupManager Groups => throw new NotImplementedException();

        private sealed class StubHubClients(List<(string Group, string Method)> calls, bool shouldThrow) : IHubClients
        {
            public IClientProxy Group(string groupName) => new StubProxy(groupName, calls, shouldThrow);
            public IClientProxy All => throw new NotImplementedException();
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();
            public IClientProxy Client(string connectionId) => throw new NotImplementedException();
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotImplementedException();
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotImplementedException();
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotImplementedException();
            public IClientProxy User(string userId) => throw new NotImplementedException();
            public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotImplementedException();
        }

        private sealed class StubProxy(string groupName, List<(string Group, string Method)> calls, bool shouldThrow) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                if (shouldThrow) throw new InvalidOperationException("SignalR desconectado");
                calls.Add((groupName, method));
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
        await conn.ExecuteAsync("""
            CREATE TABLE notification(
                id serial PRIMARY KEY,
                title text NOT NULL,
                message text,
                type int DEFAULT 0,
                read bool NOT NULL DEFAULT false,
                read_at timestamptz,
                destination_url text,
                created_at timestamptz NOT NULL DEFAULT now(),
                user_id uuid NOT NULL,
                feedback_id bigint
            );
            """);
    }

    public async Task DisposeAsync()
    {
        if (admin == null) return;
        NpgsqlConnection.ClearAllPools();
        await using var root = new NpgsqlConnection(admin);
        await root.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
    }

    private static NotificationsController Controller(NpgsqlConnection conn, Guid userId, IHubContext<NotificationsHub> hub)
    {
        var ctrl = new NotificationsController(conn, hub);
        ctrl.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString())
                ], "Test"))
            }
        };
        return ctrl;
    }

    [Fact]
    public async Task History_rejects_out_of_range_page()
    {
        await using var conn = new NpgsqlConnection();
        var ctrl = Controller(conn, userA, new StubHubContext());
        Assert.IsType<BadRequestObjectResult>(await ctrl.History(0));
        Assert.IsType<BadRequestObjectResult>(await ctrl.History(-5));
        Assert.IsType<BadRequestObjectResult>(await ctrl.History(100001));
    }

    [NotificationPostgresFact]
    public async Task History_returns_paginated_items_and_unread_count_for_current_user_only()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync("""
            INSERT INTO notification(title,message,read,destination_url,user_id,created_at) VALUES
            ('Aviso A1','Primero',false,'/retroalimentacion/1',@UserA,now()-interval '2 minutes'),
            ('Aviso A2','Segundo',true,'/chat',@UserA,now()-interval '1 minute'),
            ('Aviso A3','Tercero',false,'/retroalimentacion/2',@UserA,now()),
            ('Aviso B1','Ajeno',false,'/chat',@UserB,now());
            """, new { UserA = userA, UserB = userB });

        var ctrl = Controller(conn, userA, new StubHubContext());
        var result = Assert.IsType<OkObjectResult>(await ctrl.History(1));
        var json = System.Text.Json.JsonSerializer.SerializeToNode(result.Value)!;

        Assert.Equal(3, (int)json["total"]!);
        Assert.Equal(2, (int)json["unread"]!);
        Assert.Equal(1, (int)json["page"]!);
        Assert.Equal(20, (int)json["pageSize"]!);
        var items = json["items"]!.AsArray();
        Assert.Equal(3, items.Count);
        Assert.Equal("Aviso A3", (string)items[0]!["title"]!);
    }

    [NotificationPostgresFact]
    public async Task MarkRead_updates_own_notification_preserves_first_read_at_and_notifies_signalr()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        var idA = await conn.ExecuteScalarAsync<int>("""
            INSERT INTO notification(title,message,read,destination_url,user_id)
            VALUES ('Aviso A','Detalle',false,'/chat',@UserA) RETURNING id;
            """, new { UserA = userA });
        var idB = await conn.ExecuteScalarAsync<int>("""
            INSERT INTO notification(title,message,read,destination_url,user_id)
            VALUES ('Aviso B','Ajeno',false,'/chat',@UserB) RETURNING id;
            """, new { UserB = userB });

        var hub = new StubHubContext();
        var ctrl = Controller(conn, userA, hub);

        // No puede marcar la notificación de otro usuario.
        Assert.IsType<NotFoundResult>(await ctrl.MarkRead(idB));

        // Marca la propia y notifica al grupo del usuario.
        Assert.IsType<OkObjectResult>(await ctrl.MarkRead(idA));
        var firstReadAt = await conn.ExecuteScalarAsync<DateTime?>(
            "SELECT read_at FROM notification WHERE id=@Id", new { Id = idA });
        Assert.NotNull(firstReadAt);
        Assert.Single(hub.Calls);
        Assert.Equal((NotificationsHub.UserGroup(userA), "notificacionesActualizadas"), hub.Calls[0]);

        // Un segundo marcado conserva read_at original (COALESCE).
        await Task.Delay(20);
        Assert.IsType<OkObjectResult>(await ctrl.MarkRead(idA));
        var secondReadAt = await conn.ExecuteScalarAsync<DateTime?>(
            "SELECT read_at FROM notification WHERE id=@Id", new { Id = idA });
        Assert.Equal(firstReadAt, secondReadAt);
    }

    [NotificationPostgresFact]
    public async Task MarkRead_succeeds_even_if_signalr_throws()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        var idA = await conn.ExecuteScalarAsync<int>("""
            INSERT INTO notification(title,message,read,destination_url,user_id)
            VALUES ('Aviso resiliente','Detalle',false,'/chat',@UserA) RETURNING id;
            """, new { UserA = userA });

        var ctrl = Controller(conn, userA, new StubHubContext(shouldThrow: true));
        var result = Assert.IsType<OkObjectResult>(await ctrl.MarkRead(idA));
        Assert.NotNull(result.Value);
        Assert.True(await conn.ExecuteScalarAsync<bool>("SELECT read FROM notification WHERE id=@Id", new { Id = idA }));
    }
}

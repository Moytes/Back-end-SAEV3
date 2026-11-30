using Dapper;
using Models.DB;
using Npgsql;
using Services;

public sealed class ChatNotificationTests
{
    [Fact]
    public void El_destinatario_es_el_participante_que_no_envio_el_mensaje()
    {
        var docente = Guid.NewGuid();
        var especialista = Guid.NewGuid();
        var canal = new ChatChannel { Id = 1, DocenteId = docente, CounterpartId = especialista };

        Assert.Equal(especialista, ChatNotifier.RecipientOf(canal, docente));
        Assert.Equal(docente, ChatNotifier.RecipientOf(canal, especialista));
    }

    [NotificationPostgresFact]
    public async Task Los_mensajes_seguidos_reutilizan_un_solo_aviso_sin_leer()
    {
        var admin = Environment.GetEnvironmentVariable("NOTIFICATION_TEST_PG")!;
        var database = "chat_notify_" + Guid.NewGuid().ToString("N");
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        await using (var root = new NpgsqlConnection(admin))
        {
            await root.OpenAsync();
            await root.ExecuteAsync($"CREATE DATABASE {database}");
        }
        var cs = new NpgsqlConnectionStringBuilder(admin) { Database = database }.ToString();
        try
        {
            await using var connection = new NpgsqlConnection(cs);
            await connection.OpenAsync();
            await connection.ExecuteAsync("""
                CREATE TABLE notification(id serial PRIMARY KEY,title text,message text,type int,read bool,
                    destination_url text,created_at timestamptz,user_id uuid,feedback_id bigint);
                """);
            var especialista = Guid.NewGuid();

            Assert.True(await ChatNotifier.Upsert(connection, especialista));
            Assert.False(await ChatNotifier.Upsert(connection, especialista));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM notification WHERE user_id=@U", new { U = especialista }));

            // Una vez leído, el siguiente mensaje genera un aviso nuevo.
            await connection.ExecuteAsync("UPDATE notification SET read=true WHERE user_id=@U", new { U = especialista });
            Assert.True(await ChatNotifier.Upsert(connection, especialista));
            Assert.Equal(2, await connection.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM notification WHERE user_id=@U", new { U = especialista }));

            // Otro usuario no se ve afectado.
            Assert.True(await ChatNotifier.Upsert(connection, Guid.NewGuid()));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var root = new NpgsqlConnection(admin);
            await root.OpenAsync();
            await root.ExecuteAsync($"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
        }
    }
}

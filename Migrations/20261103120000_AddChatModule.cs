using Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SIAEV2.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(AppDbContext))]
    [Migration("20261103120000_AddChatModule")]
    public partial class AddChatModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE chat_channels (
                    id SERIAL PRIMARY KEY,
                    kind VARCHAR(30) NOT NULL,
                    student_id UUID NOT NULL REFERENCES student(id) ON DELETE CASCADE,
                    docente_id UUID NOT NULL REFERENCES "user"(id) ON DELETE RESTRICT,
                    counterpart_id UUID NOT NULL REFERENCES "user"(id) ON DELETE RESTRICT,
                    docente_last_read_at TIMESTAMPTZ NULL,
                    counterpart_last_read_at TIMESTAMPTZ NULL,
                    last_message_at TIMESTAMPTZ NULL,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );

                CREATE UNIQUE INDEX ux_chat_channels_student_docente_counterpart
                    ON chat_channels (student_id, docente_id, counterpart_id);
                CREATE INDEX ix_chat_channels_docente_id ON chat_channels (docente_id);
                CREATE INDEX ix_chat_channels_counterpart_id ON chat_channels (counterpart_id);

                CREATE TABLE chat_messages (
                    id BIGSERIAL PRIMARY KEY,
                    channel_id INT NOT NULL REFERENCES chat_channels(id) ON DELETE CASCADE,
                    sender_id UUID NOT NULL REFERENCES "user"(id) ON DELETE RESTRICT,
                    text VARCHAR(2000) NOT NULL,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );

                CREATE INDEX ix_chat_messages_channel_id_id ON chat_messages (channel_id, id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TABLE IF EXISTS chat_messages;
                DROP TABLE IF EXISTS chat_channels;
                """);
        }
    }
}

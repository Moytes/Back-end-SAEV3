ALTER TABLE notification ADD COLUMN IF NOT EXISTS read_at timestamptz;

CREATE TABLE IF NOT EXISTS family_feedback (
    id bigserial PRIMARY KEY,
    student_id uuid NOT NULL REFERENCES student(id) ON DELETE RESTRICT,
    author_id uuid NOT NULL REFERENCES "user"(id) ON DELETE RESTRICT,
    title varchar(180) NOT NULL,
    body text NOT NULL,
    status varchar(12) NOT NULL DEFAULT 'BORRADOR' CHECK (status IN ('BORRADOR','PUBLICADA')),
    version integer NOT NULL DEFAULT 1,
    request_id uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    published_at timestamptz,
    UNIQUE (author_id,request_id),
    CHECK ((status='PUBLICADA') = (published_at IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS ix_family_feedback_student ON family_feedback(student_id,created_at DESC);
ALTER TABLE notification ADD COLUMN IF NOT EXISTS feedback_id bigint REFERENCES family_feedback(id) ON DELETE RESTRICT;
CREATE UNIQUE INDEX IF NOT EXISTS ux_notification_feedback_user ON notification(feedback_id,user_id);
CREATE INDEX IF NOT EXISTS ix_notification_user_created ON notification(user_id,created_at DESC,id DESC);
CREATE TABLE IF NOT EXISTS notification_email_outbox (
    id bigserial PRIMARY KEY,
    notification_id integer NOT NULL UNIQUE REFERENCES notification(id) ON DELETE RESTRICT,
    status varchar(12) NOT NULL DEFAULT 'PENDIENTE' CHECK (status IN ('PENDIENTE','ENVIANDO','ENVIADA','FALLIDA','CANCELADA')),
    attempts integer NOT NULL DEFAULT 0,
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    locked_until timestamptz,
    lease_id uuid,
    sent_at timestamptz,
    last_error varchar(100),
    created_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_notification_email_pending ON notification_email_outbox(status,next_attempt_at);
CREATE TABLE IF NOT EXISTS feedback_audit (
    id bigserial PRIMARY KEY,
    feedback_id bigint NOT NULL REFERENCES family_feedback(id),
    actor_id uuid NOT NULL REFERENCES "user"(id),
    action varchar(30) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

-- El contenido se consulta mediante la API autenticada del backend.
-- RLS bloquea la lectura directa desde los roles públicos de Supabase.
ALTER TABLE family_feedback ENABLE ROW LEVEL SECURITY;
ALTER TABLE feedback_audit ENABLE ROW LEVEL SECURITY;
ALTER TABLE notification_email_outbox ENABLE ROW LEVEL SECURITY;

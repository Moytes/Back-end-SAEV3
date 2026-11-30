# Retroalimentación para la familia y notificaciones

El especialista entra al expediente del alumno y abre «Retroalimentación para la familia».
Puede guardar y continuar borradores. «Publicar y avisar a la familia» solicita confirmación,
protege la publicación contra cambios y crea un aviso para cada tutor con cuenta activa.

El contenido, los avisos y la cola de correo se confirman en una transacción PostgreSQL.
La identidad del responsable proviene del JWT. El especialista debe tener una asignación
escolar vigente para el alumno. El tutor debe estar vinculado actualmente al alumno y haber
recibido esa publicación. El sistema vuelve a validar ese vínculo al consultar el contenido.

La campana consulta el historial paginado y el contador de avisos sin leer. SignalR actualiza
las pestañas abiertas. Al reconectarse o cada minuto se recupera el estado desde PostgreSQL.
En despliegues con varios servidores, la entrega inmediata entre servidores requiere un backplane de SignalR. La consulta periódica recupera los avisos persistidos.
Abrir una retroalimentación y cargarla correctamente registra la lectura con fecha.
También se puede marcar un aviso como leído desde la campana.

## Base de datos

La migración de core es `20261119090000_AddFeedbackNotifications`.
El snapshot EF está reparado. Se puede aplicar la migración con el comando habitual de EF.
Para los entornos que usan scripts SQL, ejecutar el siguiente procedimiento en una transacción:

```sh
psql "$CORE_DB" -v ON_ERROR_STOP=1 --single-transaction \
  -f Scripts/20261119090000_AddFeedbackNotifications.sql \
  -c "INSERT INTO \"__EFMigrationsHistory\" (migration_id,product_version) VALUES ('20261119090000_AddFeedbackNotifications','10.0.5') ON CONFLICT (migration_id) DO NOTHING"
```

`CORE_DB` debe apuntar a la base core del entorno que se va a actualizar.
El script puede ejecutarse nuevamente. Conservar el procedimiento de migraciones del proyecto
para los demás cambios pendientes del entorno.

Se reutiliza `notification` y se agregan `read_at` y `feedback_id`.
Los avisos antiguos leídos conservan una fecha de lectura desconocida.
Las nuevas tablas son `family_feedback`, `feedback_audit` y `notification_email_outbox`.
La auditoría registra identificadores, acción y fecha. Las tres tablas nuevas tienen RLS
habilitado sin políticas de acceso público. El backend debe conectarse como propietario
de esas tablas o con un rol autorizado que omita RLS. Los clientes consultan la API del backend.

## Correo

Por defecto, el correo está deshabilitado y las entregas quedan en la cola.
Para activar el procesamiento, configurar en el servicio core:

- `Notifications__EmailEnabled=true`
- `Notifications__PublicUrl=https://DOMINIO-DE-SIEMBRAEDU`
- `Email__SmtpHost`
- `Email__SmtpPort`, normalmente 587 con STARTTLS o 465 con TLS implícito
- `Email__Username`
- `Email__Password`
- `Email__FromAddress`
- `Email__FromName=SiembraEdu`

Guardar las credenciales en los secretos o variables del despliegue.
Al activar el correo se procesan también las entregas pendientes.
El mensaje contiene un aviso genérico y un enlace. El contenido de la retroalimentación
se consulta después de iniciar sesión. El enlace conserva el destino durante el login.

El worker usa una reserva temporal por entrega y `SKIP LOCKED` para permitir varias
instancias. Reintenta hasta seis veces con espera creciente. Una caída del proceso libera
la entrega cuando vence su reserva. Un tutor inactivo o desvinculado cancela el correo.
Una respuesta SMTP ambigua o una caída después del envío puede ocasionar una repetición
del correo. El aviso en la aplicación mantiene su identidad única.

Para revisar entregas, consultar `notification_email_outbox` por estado, intentos,
siguiente intento y fecha de envío. `last_error` contiene el tipo de error.
Después de corregir la configuración, un operador puede devolver las entregas FALLIDA
seleccionadas a PENDIENTE, reiniciar attempts a 0 y fijar next_attempt_at a now().
Los avisos de la aplicación permanecen disponibles aunque falle SMTP.

## Gateway

Las rutas de `/api/retroalimentaciones` y `/api/notificaciones`, incluido su hub, se
registran en Program.cs hacia el cluster core. El middleware permite la negociación
SignalR. El controlador y el hub exigen autenticación, y cada consulta se filtra por
el usuario autenticado. El JWT por query se acepta únicamente en las rutas de hub.

## Verificación

Las pruebas PostgreSQL de core crean bases desechables `notify_test_*` y las eliminan.
Usar un servidor de pruebas con permiso para crear bases:

```sh
NOTIFICATION_TEST_PG='Host=127.0.0.1;Port=55432;Database=postgres;Username=postgres' dotnet test Tests/Core.Tests.csproj
```

Las pruebas de Angular de la campana y la retroalimentación están junto a los componentes.
La entrega al proveedor SMTP institucional requiere una prueba con la configuración real.

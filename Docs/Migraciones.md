# Migraciones de core

El snapshot de AppDbContext se reconstruyó a partir del modelo vigente con Entity Framework.
La reparación actualiza únicamente los metadatos del snapshot. No introduce una migración
que vuelva a crear las tablas existentes.

Con una conexión de core configurada, comprobar el modelo y aplicar únicamente migraciones pendientes:

```sh
dotnet ef migrations has-pending-model-changes --project SIAE-V2.csproj
dotnet ef database update --project SIAE-V2.csproj
```

La comprobación debe indicar que el modelo coincide con el último snapshot.
Las futuras modificaciones del modelo deben acompañarse de una nueva migración revisada.
Conservar los identificadores del historial existente.

Se verificó la actualización sobre una copia de la base local y la creación completa sobre
una base PostgreSQL vacía. Las comprobaciones automatizadas están en Tests/CoreSnapshotTests.cs.
La variable CORE_SCHEMA_TEST_PG permite contrastar las columnas del modelo con una base de pruebas.

Las migraciones SQL de notificaciones conservan su historial. Las tablas de retroalimentación,
auditoría y cola de correo se administran mediante SQL y no forman parte del modelo EF.

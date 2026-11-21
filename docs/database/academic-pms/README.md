# Base de datos de Academic PMS

Academic PMS usa la base PostgreSQL `rental_management`, creada por `infrastructure/compose/postgres/init-databases.sql`. Ese archivo crea el usuario y la base, pero no crea sus tablas.

El modelo relacional se define mediante las entidades y `apps/academic-pms/Infrastructure/Persistence/PmsDbContext.cs`. EF Core materializa y evoluciona el modelo mediante migraciones. Academic PMS no ejecuta `Migrate()` al iniciar; la actualización del esquema es un paso explícito del procedimiento de instalación.

## Versiones documentadas

- [v1: esquema previo a integrations-core](./v1/README.md): línea base relacional de Academic PMS anterior a la integración externa.

## Esquema y datos son pasos diferentes

1. **Base vacía:** Compose crea `rental_management`.
2. **Esquema:** EF Core aplica migraciones y crea/actualiza las tablas.
3. **Datos iniciales:** el modelo incluye canales de catálogo; Inside Airbnb se carga después usando los endpoints del PMS.

La importación de Inside Airbnb no es un seed SQL ni una migración. Su procedimiento, archivos, hashes y cantidades esperadas están en [la guía de importación](../../apps/academic-pms/importacion-inside-airbnb.md).

## Evolución del esquema con EF Core

Cada cambio del modelo relacional debe generar una migración EF Core y versionarse junto con el código de Academic PMS. La migración registra las operaciones de esquema (`Up`/`Down`) y el snapshot del modelo. EF Core compara el modelo con el snapshot de la última migración; no detecta automáticamente modificaciones hechas directamente en PostgreSQL.

Antes de generar una migración, se inspecciona la secuencia reconocida por el proyecto y el historial aplicado en la base:

```powershell
dotnet ef migrations list `
  --project apps/academic-pms/AcademicPms.csproj `
  --startup-project apps/academic-pms/AcademicPms.csproj

docker compose exec postgres psql -U postgres -d rental_management `
  -c 'SELECT migration_id, product_version FROM "__EFMigrationsHistory" ORDER BY migration_id;'
```

Cuando existe un snapshot de migración, `migrations add` genera el cambio entre ese modelo y el nuevo. Si el proyecto no cuenta con un historial de migraciones, EF Core genera una migración inicial con todas las tablas del modelo actual; esta se aplica a una base vacía, no a una base que ya contiene esas tablas.

Desde la raíz del repositorio, para un cambio nuevo del modelo:

```powershell
dotnet ef migrations add <NombreDescriptivo> `
  --project apps/academic-pms/AcademicPms.csproj `
  --startup-project apps/academic-pms/AcademicPms.csproj `
  --output-dir Infrastructure/Migrations
```

Después de revisar los archivos generados, se puede crear un script SQL para inspección o despliegue y aplicar la migración a la base configurada:

```powershell
dotnet ef migrations script `
  --project apps/academic-pms/AcademicPms.csproj `
  --startup-project apps/academic-pms/AcademicPms.csproj `
  --output <ruta-del-script.sql>

dotnet ef database update `
  --project apps/academic-pms/AcademicPms.csproj `
  --startup-project apps/academic-pms/AcademicPms.csproj
```

El comando `migrations add` requiere el SDK y las dependencias restauradas, pero no que PostgreSQL esté levantado. `database update` sí requiere acceso a la base destino. Deben versionarse los archivos de migración y el snapshot; el SQL generado es un artefacto de revisión/despliegue y no sustituye el historial EF. La tabla `__EFMigrationsHistory` registra las migraciones aplicadas en cada base.

La guía de instalación identifica `20260927060537_InitialPms` y `20260928200414_ExpandPropertyForInsideAirbnb` como versiones anteriores de esta línea base. La secuencia de archivos EF y `__EFMigrationsHistory` debe ser compatible. Una migración inicial generada de nuevo no debe aplicarse sobre una base que ya contiene las tablas.

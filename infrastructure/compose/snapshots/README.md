# Restauración manual de la línea base

Estos comandos restauran los tres snapshots en un proyecto Compose nuevo por ejecución. Requieren Docker accesible, Compose con soporte para `!reset`, `!override` y `up --wait --wait-timeout`, y PowerShell 5.1 o posterior en Windows o Bash en Linux. El override sigue el mecanismo de aislamiento utilizado por Experiment Runner.

## Uso

Desde la raíz del repositorio, en PowerShell para Windows.

```powershell
.\infrastructure\compose\snapshots\restore.ps1
```

En Bash para Linux.

```bash
bash infrastructure/compose/snapshots/restore.sh
```

Ambos usan por defecto los siguientes archivos, relativos a la raíz del repositorio aunque se invoquen desde otro directorio.

```text
tmp/experiment-seeds/pms.dump
tmp/experiment-seeds/ota-a.dump
tmp/experiment-seeds/ota-b.dump
```

También se puede indicar otro directorio. Una ruta relativa proporcionada explícitamente se interpreta desde el directorio de trabajo del usuario.

```powershell
.\infrastructure\compose\snapshots\restore.ps1 -SnapshotDirectory 'D:\Snapshots del laboratorio'
```

```bash
bash infrastructure/compose/snapshots/restore.sh '/home/usuario/Snapshots del laboratorio'
```

La validación de los tres archivos, incluida la comprobación de que tengan contenido, se realiza antes de invocar Docker. Los errores muestran la ruta y la base correspondiente.

## Aislamiento y restauración

Cada ejecución genera un nombre de proyecto `sync-baseline-<fecha UTC>-<identificador aleatorio>`. El archivo compartido `compose.restore.yaml` se combina con el `compose.yaml` de la raíz. Permite que Compose asigne el nombre del contenedor y un puerto libre en `127.0.0.1`. El volumen `postgres-data` pertenece al proyecto generado y conserva el estado restaurado. El archivo compartido `restore.env` hace explícita la configuración de entorno usada en lugar del `.env` de la raíz.

El servicio PostgreSQL utiliza la imagen y el script `init-databases.sql` definidos en el repositorio. La comprobación de disponibilidad consulta el servidor mediante TCP y la espera de arranque tiene un máximo de 120 segundos. El script de inicialización crea las bases y sus propietarios antes de la restauración.

| Archivo | Base | Rol de restauración |
|---|---|---|
| `pms.dump` | `rental_management` | `rental_management_user` |
| `ota-a.dump` | `ota_a_simulator_db` | `ota_a_simulator_user` |
| `ota-b.dump` | `ota_b_simulator_db` | `ota_b_simulator_user` |

Las opciones de `pg_restore` coinciden con `RestoreAsync` de `apps/experiment-runner/Lab.cs`.

```text
-U postgres -d <base> --role=<propietario>
--no-owner --no-privileges --single-transaction --exit-on-error
```

La conexión utiliza `postgres` y `--role` establece el propietario bajo el cual se ejecuta la restauración. Cada dump se copia al contenedor mediante `docker compose cp` y se restaura en una transacción independiente. Los archivos originales y las copias de `/tmp/` quedan disponibles. Si falla una restauración, las bases que ya se restauraron conservan sus resultados y la transacción fallida se revierte según las opciones de PostgreSQL. Cada reejecución del comando crea otro proyecto.

## Comprobaciones de alta inicial

Tras restaurar los tres archivos se consultan estos cuatro conteos.

| Base | Tabla | Valor requerido |
|---|---|---|
| `rental_management` | `public.publications` | `0` |
| `rental_management` | `public.publication_operations` | `0` |
| `ota_a_simulator_db` | `public.properties` | `0` |
| `ota_b_simulator_db` | `public.listings` | `0` |

Se imprime el resultado individual de cada comprobación. Un conteo mayor que cero señala que los respaldos contienen estado previo de publicación incompatible con la línea base de alta inicial. Un error al consultar una tabla deja la comprobación identificada como fallida y se continúa con las demás consultas.

Las cuatro comprobaciones acreditan esas condiciones de la línea base. La elegibilidad del alojamiento y la cobertura de siete noches se verifican en el escenario manual de E2, utilizando la muestra y la ventana elegidas. La activación de E1, E2 o E3 corresponde a quien ejecuta el escenario.

| Código de salida | Resultado |
|---|---|
| `0` | Las tres restauraciones y los cuatro conteos terminaron correctamente. |
| `1` | Error de Docker, restauración o comprobación SQL. Se informa el paso y la base. |
| `2` | Snapshot ausente o vacío. Bash también utiliza este código ante argumentos de uso inválidos. |
| `3` | Restauración completa con discrepancias en los conteos de la línea base. |

## Identificar e inspeccionar el entorno

La salida final muestra el proyecto, el nombre real del contenedor y su ID cuando pudo identificarse. Los recursos se conservan para inspección tanto al finalizar correctamente como ante un error posterior a su creación.

Con el nombre impreso como `<proyecto>`, se pueden identificar contenedores y volúmenes mediante sus etiquetas.

```text
docker ps -a --filter label=com.docker.compose.project=<proyecto>
docker volume ls --filter label=com.docker.compose.project=<proyecto>
docker inspect <contenedor>
```

Para consultar el puerto asignado, desde la raíz del repositorio se utiliza la misma combinación de archivos.

```text
docker compose --project-name <proyecto> --env-file infrastructure/compose/snapshots/restore.env -f compose.yaml -f infrastructure/compose/snapshots/compose.restore.yaml port postgres 5432
```

La restauración conserva el proyecto y sus volúmenes. Los scripts realizan la preparación de las bases y dejan su inspección y la ejecución del escenario como acciones manuales posteriores.

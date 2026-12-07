# Restauración de las bases originales

Los scripts restauran los tres snapshots **en `sync-lab-postgres`**, el contenedor PostgreSQL del entorno original de Lab Console (`localhost:5173` en la configuración predeterminada).

Reemplazan los objetos incluidos en los snapshots y sus datos. No crean proyectos, contenedores ni volúmenes nuevos. No modifican las copias `sync-e2-…` o `sync-baseline-…` y no aceptan cambiar el destino mediante parámetros o variables de entorno.

## Uso

Requieren Docker accesible, `sync-lab-postgres` en ejecución y PowerShell 5.1 o posterior en Windows o Bash en Linux. Las tres bases y sus roles deben existir en ese contenedor.

Antes de ejecutar, detené las estrategias que escriben en las bases originales y evitá enviar pedidos o mutaciones durante la restauración. Los scripts no detienen ni reinician servicios y no borran los diarios, colas o estados persistidos de las estrategias. No ejecutes dos restauraciones simultáneas.

Desde la raíz del repositorio, en PowerShell:

```powershell
.\infrastructure\compose\snapshots\restore.ps1
```

En Bash:

```bash
bash infrastructure/compose/snapshots/restore.sh
```

Ambos utilizan por defecto `tmp/experiment-seeds`, relativo a la raíz del repositorio aunque se invoquen desde otro directorio.

| Snapshot | Base original | Rol de restauración |
|---|---|---|
| `pms.dump` | `rental_management` | `rental_management_user` |
| `ota-a.dump` | `ota_a_simulator_db` | `ota_a_simulator_user` |
| `ota-b.dump` | `ota_b_simulator_db` | `ota_b_simulator_user` |

Se puede indicar otro directorio de snapshots. Esto cambia los archivos de entrada, **no el contenedor de destino**. Una ruta relativa explícita se interpreta desde el directorio de trabajo del usuario.

```powershell
.\infrastructure\compose\snapshots\restore.ps1 -SnapshotDirectory 'D:\Snapshots del laboratorio'
```

```bash
bash infrastructure/compose/snapshots/restore.sh '/home/usuario/Snapshots del laboratorio'
```

## Selección del destino y restauración

1. Se comprueba que los tres archivos existan y tengan contenido, antes de invocar Docker.
2. Se inspecciona el contenedor con nombre exacto `sync-lab-postgres`. Si falta o está detenido, el script falla sin crear ni elegir otro contenedor.
3. Se fija su ID para todas las operaciones posteriores y se verifica la disponibilidad de PostgreSQL por TCP dentro del contenedor.
4. Se copian los tres snapshots a `/tmp/restore-original-<archivo>` y se comprueba que `pg_restore --list` pueda leer cada archivo, antes de modificar cualquier base.
5. Se restaura cada base usando estas opciones:

```text
-U postgres -d <base> --role=<propietario>
--no-owner --no-privileges --clean --if-exists
--single-transaction --exit-on-error
```

`--clean --if-exists` elimina los objetos incluidos en el dump antes de recrearlos y cargar sus datos. Esto permite restaurar sobre las bases que conservan la corrida de E1, en lugar de intentar cargar un dump sobre tablas existentes sin limpiarlas.

La limpieza y restauración de cada base comparten una transacción. Si una falla, esa transacción se revierte y el script se detiene. Las bases restauradas previamente conservan sus resultados: **no hay una transacción común a las tres bases**. Los archivos de origen y las copias del contenedor quedan disponibles.

`--clean` no elimina objetos adicionales ajenos al snapshot. Si hubo cambios de esquema respecto de los respaldos, la restauración puede fallar por dependencias y debe revisarse antes de continuar.

Los scripts no dependen del proyecto Compose activo ni del `.env`, y ya no utilizan `compose.restore.yaml` o `restore.env`. Cada reejecución restaura el mismo contenedor original. El comportamiento de Experiment Runner no cambia.

## Comprobaciones finales

Tras restaurar las tres bases se consultan estos cuatro conteos en el mismo contenedor:

| Base | Tabla | Valor requerido |
|---|---|---|
| `rental_management` | `public.publications` | `0` |
| `rental_management` | `public.publication_operations` | `0` |
| `ota_a_simulator_db` | `public.properties` | `0` |
| `ota_b_simulator_db` | `public.listings` | `0` |

Se imprime cada resultado. Un valor mayor que cero indica que las bases originales no cumplen la línea base; hay que revisar los snapshots y posibles escrituras concurrentes. Un error de consulta se identifica y se continúa con las demás comprobaciones.

La salida final identifica `sync-lab-postgres` y su ID cuando pudo verificarse. Los errores indican el paso y la base. Estos conteos no certifican elegibilidad, cobertura de calendario ni convergencia.

| Código de salida | Resultado |
|---|---|
| `0` | Tres restauraciones completadas y cuatro conteos en cero. |
| `1` | Error de Docker, destino, disponibilidad, archivo, restauración o consulta. |
| `2` | Snapshot ausente o vacío. Bash también devuelve este código ante argumentos inválidos. |
| `3` | Restauración completa con discrepancias en los conteos. |

Después de una restauración exitosa, pulsá **Actualizar** en Lab Console. Para `1000043599728796614`, con la línea base sin publicaciones, las tarjetas deben mostrar **Publicación sin vínculo**. El catálogo externo debe quedar vacío. Si volvés a iniciar una estrategia, sus nuevos pedidos o su estado persistido pueden volver a modificar estas bases.

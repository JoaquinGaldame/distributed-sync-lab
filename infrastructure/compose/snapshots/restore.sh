#!/usr/bin/env bash
set -euo pipefail

if (( $# > 1 )); then
    printf 'Uso: bash %s [directorio-de-snapshots]\n' "$0" >&2
    exit 2
fi

script_directory="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
repository_root="$(cd -- "$script_directory/../../.." && pwd -P)"
snapshot_directory="${1:-$repository_root/tmp/experiment-seeds}"
if [[ "$snapshot_directory" != /* ]]; then
    snapshot_directory="$PWD/$snapshot_directory"
fi

databases=(rental_management ota_a_simulator_db ota_b_simulator_db)
roles=(rental_management_user ota_a_simulator_user ota_b_simulator_user)
files=(pms.dump ota-a.dump ota-b.dump)

# Validate every input before invoking Docker or changing the original databases.
invalid_snapshots=0
for index in "${!databases[@]}"; do
    path="$snapshot_directory/${files[$index]}"
    if [[ ! -f "$path" ]]; then
        printf "ERROR paso=validar-snapshot base=%s: falta el archivo '%s'.\n" "${databases[$index]}" "$path" >&2
        invalid_snapshots=1
    elif [[ ! -s "$path" ]]; then
        printf "ERROR paso=validar-snapshot base=%s: el archivo '%s' esta vacio.\n" "${databases[$index]}" "$path" >&2
        invalid_snapshots=1
    fi
done
if (( invalid_snapshots != 0 )); then
    exit 2
fi

step=verificar-docker
database_name='rental_management, ota_a_simulator_db, ota_b_simulator_db'
if ! command -v docker >/dev/null 2>&1; then
    printf 'ERROR paso=%s base=%s: docker no esta disponible en PATH.\n' "$step" "$database_name" >&2
    exit 1
fi

container_id=''
container_name='sync-lab-postgres'

summary() {
    printf '\nContenedor PostgreSQL: %s\n' "$container_name"
    if [[ -n "$container_id" ]]; then
        printf 'ID del contenedor: %s\n' "$container_id"
    fi
    printf 'No se crean proyectos, contenedores ni volumenes nuevos. Las copias aisladas no se modifican.\n'
}
trap summary EXIT
trap 'printf "Interrupcion en paso=%s base=%s\n" "$step" "$database_name" >&2; exit 130' INT TERM

run_docker() {
    local native_exit_code=0
    docker "$@" || native_exit_code=$?
    if (( native_exit_code != 0 )); then
        printf 'ERROR paso=%s base=%s: Docker termino con codigo %s.\n' "$step" "$database_name" "$native_exit_code" >&2
        return 1
    fi
}

printf 'Destino fijo: %s (bases originales de Lab Console).\n' "$container_name"
printf 'Se reemplazaran los objetos incluidos en los snapshots y sus datos. Las estrategias y los pedidos de escritura deben estar detenidos.\n'

step=identificar-contenedor
identity="$(run_docker inspect --type container --format '{{.Id}}|{{.Name}}|{{.State.Running}}' "$container_name")"
IFS='|' read -r container_id inspected_name running <<< "$identity"
if [[ ! "$container_id" =~ ^[0-9a-f]{64}$ || "$inspected_name" != '/sync-lab-postgres' || "$running" != true ]]; then
    printf 'ERROR paso=%s: debe existir sync-lab-postgres y estar en ejecucion. No se creara ni elegira otro destino.\n' "$step" >&2
    exit 1
fi
# Pin every following command to the inspected container, even if a name is reused.
step=verificar-disponibilidad
run_docker exec "$container_id" pg_isready -h 127.0.0.1 -U postgres

# Copy and validate all three archives before the first destructive restore.
for index in "${!databases[@]}"; do
    database_name="${databases[$index]}"
    source="$snapshot_directory/${files[$index]}"
    destination="/tmp/restore-original-${files[$index]}"

    step=copiar-snapshot
    printf 'Copiando %s para %s\n' "$source" "$database_name"
    run_docker cp "$source" "$container_id:$destination"
    step=validar-archivo-pg-restore
    run_docker exec "$container_id" pg_restore --list "$destination" >/dev/null
done

for index in "${!databases[@]}"; do
    database_name="${databases[$index]}"
    destination="/tmp/restore-original-${files[$index]}"
    step=restaurar-snapshot
    printf 'Restaurando %s con rol %s\n' "$database_name" "${roles[$index]}"
    run_docker exec "$container_id" pg_restore -U postgres -d "$database_name" \
        "--role=${roles[$index]}" --no-owner --no-privileges --clean --if-exists --single-transaction --exit-on-error "$destination"
done

check_databases=(rental_management rental_management ota_a_simulator_db ota_b_simulator_db)
tables=(publications publication_operations properties listings)
labels=('Publicaciones PMS' 'Operaciones PMS' 'Propiedades OTA A' 'Anuncios OTA B')
query_failures=0
discrepancies=0
for index in "${!tables[@]}"; do
    database_name="${check_databases[$index]}"
    step="comprobar-linea-base/${tables[$index]}"
    if count="$(run_docker exec "$container_id" psql -X -U postgres -d "$database_name" \
        -At -v ON_ERROR_STOP=1 -c "SELECT count(*) FROM public.${tables[$index]};")"; then
        if [[ ! "$count" =~ ^[0-9]+$ ]]; then
            printf "ERROR paso=%s base=%s: conteo invalido '%s'.\n" "$step" "$database_name" "$count" >&2
            printf '%s: ERROR de comprobacion\n' "${labels[$index]}"
            query_failures=$((query_failures + 1))
        elif [[ "$count" == 0 ]]; then
            printf '%s: %s [OK]\n' "${labels[$index]}" "$count"
        else
            printf '%s: %s [DISCREPANCIA: se esperaba 0]\n' "${labels[$index]}" "$count"
            discrepancies=$((discrepancies + 1))
        fi
    else
        printf '%s: ERROR de comprobacion\n' "${labels[$index]}"
        query_failures=$((query_failures + 1))
    fi
done

if (( query_failures > 0 )); then
    printf 'La restauracion termino, pero la verificacion de la linea base quedo incompleta.\n' >&2
    exit 1
elif (( discrepancies > 0 )); then
    printf 'Las bases originales no cumplen la linea base de alta inicial. Revisa los snapshots y si hubo escrituras concurrentes. Se requieren los cuatro conteos en cero.\n' >&2
    exit 3
fi

printf 'Restauracion del entorno original completada. Linea base de alta inicial verificada.\n'

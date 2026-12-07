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

# Validate every input before invoking Docker or creating a project.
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

random_suffix="$(od -An -N8 -tx1 /dev/urandom | tr -d ' \n')"
project="sync-baseline-$(date -u +%Y%m%d-%H%M%S)-$random_suffix"
container_id=''
container_name='(sin identificar)'
compose_arguments=(
    compose --project-name "$project"
    --project-directory "$repository_root"
    --env-file "$script_directory/restore.env"
    -f "$repository_root/compose.yaml"
    -f "$script_directory/compose.restore.yaml"
)

summary() {
    printf '\nProyecto Compose: %s\nContenedor PostgreSQL: %s\n' "$project" "$container_name"
    if [[ -n "$container_id" ]]; then
        printf 'ID del contenedor: %s\n' "$container_id"
    fi
    printf 'Se conservan los recursos que Docker haya creado para este proyecto.\n'
    printf 'Inspeccion por etiqueta: docker ps -a --filter label=com.docker.compose.project=%s\n' "$project"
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

printf 'Proyecto aislado: %s\n' "$project"
step=validar-compose
run_docker "${compose_arguments[@]}" config --quiet

step=iniciar-postgres-y-esperar-disponibilidad
run_docker "${compose_arguments[@]}" up -d --no-deps --wait --wait-timeout 120 postgres

step=identificar-contenedor
container_id="$(run_docker "${compose_arguments[@]}" ps --all --quiet postgres)"
if [[ -z "$container_id" || "$container_id" =~ [[:space:]] ]]; then
    printf 'ERROR paso=%s base=%s: Compose debe devolver exactamente un contenedor PostgreSQL.\n' "$step" "$database_name" >&2
    exit 1
fi
container_name="$(run_docker inspect --format '{{.Name}}' "$container_id")"
container_name="${container_name#/}"
if [[ -z "$container_name" ]]; then
    printf 'ERROR paso=%s base=%s: Docker devolvio un nombre de contenedor vacio.\n' "$step" "$database_name" >&2
    exit 1
fi

for index in "${!databases[@]}"; do
    database_name="${databases[$index]}"
    source="$snapshot_directory/${files[$index]}"
    destination="/tmp/${files[$index]}"

    step=copiar-snapshot
    printf 'Copiando %s para %s\n' "$source" "$database_name"
    run_docker "${compose_arguments[@]}" cp "$source" "postgres:$destination"

    step=restaurar-snapshot
    printf 'Restaurando %s con rol %s\n' "$database_name" "${roles[$index]}"
    run_docker "${compose_arguments[@]}" exec -T postgres pg_restore -U postgres -d "$database_name" \
        "--role=${roles[$index]}" --no-owner --no-privileges --single-transaction --exit-on-error "$destination"
done

check_databases=(rental_management rental_management ota_a_simulator_db ota_b_simulator_db)
tables=(publications publication_operations properties listings)
labels=('Publicaciones PMS' 'Operaciones PMS' 'Propiedades OTA A' 'Anuncios OTA B')
query_failures=0
discrepancies=0
for index in "${!tables[@]}"; do
    database_name="${check_databases[$index]}"
    step="comprobar-linea-base/${tables[$index]}"
    if count="$(run_docker "${compose_arguments[@]}" exec -T postgres psql -X -U postgres -d "$database_name" \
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
    printf 'Los dumps contienen registros de publicaciones, operaciones o alojamientos externos. La linea base de alta inicial requiere los cuatro conteos en cero.\n' >&2
    exit 3
fi

printf 'Restauracion completada. Linea base de alta inicial verificada.\n'

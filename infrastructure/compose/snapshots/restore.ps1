#requires -Version 5.1
param(
    [string]$SnapshotDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
if ([string]::IsNullOrWhiteSpace($SnapshotDirectory)) {
    $SnapshotDirectory = Join-Path $repositoryRoot 'tmp/experiment-seeds'
}
$SnapshotDirectory = [System.IO.Path]::GetFullPath($SnapshotDirectory)

$databases = @(
    @{ Name = 'rental_management'; Role = 'rental_management_user'; File = 'pms.dump' },
    @{ Name = 'ota_a_simulator_db'; Role = 'ota_a_simulator_user'; File = 'ota-a.dump' },
    @{ Name = 'ota_b_simulator_db'; Role = 'ota_b_simulator_user'; File = 'ota-b.dump' }
)

# Validate every input before invoking Docker or changing the original databases.
$invalidSnapshots = $false
foreach ($database in $databases) {
    $path = Join-Path $SnapshotDirectory $database.File
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        [Console]::Error.WriteLine("ERROR paso=validar-snapshot base=$($database.Name): falta el archivo '$path'.")
        $invalidSnapshots = $true
    }
    elseif ((Get-Item -LiteralPath $path).Length -eq 0) {
        [Console]::Error.WriteLine("ERROR paso=validar-snapshot base=$($database.Name): el archivo '$path' esta vacio.")
        $invalidSnapshots = $true
    }
}
if ($invalidSnapshots) {
    exit 2
}

function Invoke-Docker {
    param([string[]]$Arguments)

    # Native stderr stays visible. Capture only stdout for IDs and SQL counts.
    # Continue also permits explicit exit-code handling in Windows PowerShell 5.1.
    $ErrorActionPreference = 'Continue'
    $output = & docker @Arguments
    $nativeExitCode = $LASTEXITCODE
    if ($nativeExitCode -ne 0) {
        throw "Docker termino con codigo $nativeExitCode. $($output -join [Environment]::NewLine)"
    }
    return ($output -join [Environment]::NewLine)
}

$containerName = 'sync-lab-postgres'
$containerId = ''
$step = 'verificar-docker'
$databaseName = 'rental_management, ota_a_simulator_db, ota_b_simulator_db'
$exitCode = 1
try {
    $null = Get-Command docker -ErrorAction Stop
    Write-Host "Destino fijo: $containerName (bases originales de Lab Console)."
    Write-Host 'Se reemplazaran los objetos incluidos en los snapshots y sus datos. Las estrategias y los pedidos de escritura deben estar detenidos.'

    $step = 'identificar-contenedor'
    $identity = (Invoke-Docker -Arguments @('inspect', '--type', 'container', '--format', '{{.Id}}|{{.Name}}|{{.State.Running}}', $containerName)).Trim().Split('|')
    if ($identity.Count -ne 3 -or $identity[0] -notmatch '^[0-9a-f]{64}$' -or $identity[1] -ne '/sync-lab-postgres' -or $identity[2] -ne 'true') {
        throw 'Debe existir el contenedor sync-lab-postgres y estar en ejecucion. No se creara ni elegira otro destino.'
    }
    # Pin every following command to the inspected container, even if a name is reused.
    $containerId = $identity[0]
    $step = 'verificar-disponibilidad'
    $null = Invoke-Docker -Arguments @('exec', $containerId, 'pg_isready', '-h', '127.0.0.1', '-U', 'postgres')

    # Copy and validate all three archives before the first destructive restore.
    foreach ($database in $databases) {
        $databaseName = $database.Name
        $source = Join-Path $SnapshotDirectory $database.File
        $destination = '/tmp/restore-original-' + $database.File
        $step = 'copiar-snapshot'
        Write-Host "Copiando $source para $databaseName"
        $null = Invoke-Docker -Arguments @('cp', $source, "${containerId}:$destination")
        $step = 'validar-archivo-pg-restore'
        $null = Invoke-Docker -Arguments @('exec', $containerId, 'pg_restore', '--list', $destination)
    }

    foreach ($database in $databases) {
        $databaseName = $database.Name
        $destination = '/tmp/restore-original-' + $database.File

        $step = 'restaurar-snapshot'
        Write-Host "Restaurando $databaseName con rol $($database.Role)"
        $null = Invoke-Docker -Arguments @(
            'exec', $containerId, 'pg_restore', '-U', 'postgres', '-d', $databaseName,
            "--role=$($database.Role)", '--no-owner', '--no-privileges',
            '--clean', '--if-exists', '--single-transaction', '--exit-on-error', $destination
        )
    }

    $checks = @(
        @{ Database = 'rental_management'; Table = 'publications'; Label = 'Publicaciones PMS' },
        @{ Database = 'rental_management'; Table = 'publication_operations'; Label = 'Operaciones PMS' },
        @{ Database = 'ota_a_simulator_db'; Table = 'properties'; Label = 'Propiedades OTA A' },
        @{ Database = 'ota_b_simulator_db'; Table = 'listings'; Label = 'Anuncios OTA B' }
    )
    $queryFailures = 0
    $discrepancies = 0
    foreach ($check in $checks) {
        $databaseName = $check.Database
        $step = 'comprobar-linea-base/' + $check.Table
        try {
            $count = (Invoke-Docker -Arguments @(
                'exec', $containerId, 'psql', '-X', '-U', 'postgres', '-d', $databaseName,
                '-At', '-v', 'ON_ERROR_STOP=1', '-c', "SELECT count(*) FROM public.$($check.Table);"
            )).Trim()
            if ($count -notmatch '^[0-9]+$') {
                throw "El conteo devuelto es invalido: '$count'."
            }
            if ($count -eq '0') {
                Write-Host "$($check.Label): $count [OK]"
            }
            else {
                Write-Host "$($check.Label): $count [DISCREPANCIA: se esperaba 0]"
                $discrepancies++
            }
        }
        catch {
            [Console]::Error.WriteLine("ERROR paso=$step base=$databaseName`: $($_.Exception.Message)")
            Write-Host "$($check.Label): ERROR de comprobacion"
            $queryFailures++
        }
    }

    if ($queryFailures -gt 0) {
        [Console]::Error.WriteLine('La restauracion termino, pero la verificacion de la linea base quedo incompleta.')
        $exitCode = 1
    }
    elseif ($discrepancies -gt 0) {
        [Console]::Error.WriteLine('Las bases originales no cumplen la linea base de alta inicial. Revisa los snapshots y si hubo escrituras concurrentes. Se requieren los cuatro conteos en cero.')
        $exitCode = 3
    }
    else {
        Write-Host 'Restauracion del entorno original completada. Linea base de alta inicial verificada.'
        $exitCode = 0
    }
}
catch {
    [Console]::Error.WriteLine("ERROR paso=$step base=$databaseName`: $($_.Exception.Message)")
    $exitCode = 1
}
finally {
    Write-Host "Contenedor PostgreSQL: $containerName"
    if ($containerId) { Write-Host "ID del contenedor: $containerId" }
    Write-Host 'No se crean proyectos, contenedores ni volumenes nuevos. Las copias aisladas no se modifican.'
}

exit $exitCode

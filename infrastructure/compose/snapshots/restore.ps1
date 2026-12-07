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

# Validate every input before invoking Docker or creating a project.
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

$timestamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss', [Globalization.CultureInfo]::InvariantCulture)
$suffix = [Guid]::NewGuid().ToString('N').Substring(0, 16)
$project = "sync-baseline-$timestamp-$suffix"
$containerId = ''
$containerName = '(sin identificar)'
$step = 'verificar-docker'
$databaseName = 'rental_management, ota_a_simulator_db, ota_b_simulator_db'
$exitCode = 1
$composeArguments = @(
    'compose', '--project-name', $project,
    '--project-directory', $repositoryRoot,
    '--env-file', (Join-Path $PSScriptRoot 'restore.env'),
    '-f', (Join-Path $repositoryRoot 'compose.yaml'),
    '-f', (Join-Path $PSScriptRoot 'compose.restore.yaml')
)

try {
    $null = Get-Command docker -ErrorAction Stop
    Write-Host "Proyecto aislado: $project"

    $step = 'validar-compose'
    $null = Invoke-Docker -Arguments ($composeArguments + @('config', '--quiet'))

    $step = 'iniciar-postgres-y-esperar-disponibilidad'
    $startup = Invoke-Docker -Arguments ($composeArguments + @('up', '-d', '--no-deps', '--wait', '--wait-timeout', '120', 'postgres'))
    if ($startup) { Write-Host $startup }

    $step = 'identificar-contenedor'
    $containerId = (Invoke-Docker -Arguments ($composeArguments + @('ps', '--all', '--quiet', 'postgres'))).Trim()
    if (-not $containerId -or $containerId -match '\s') {
        throw 'Compose debe devolver exactamente un contenedor PostgreSQL.'
    }
    $containerName = (Invoke-Docker -Arguments @('inspect', '--format', '{{.Name}}', $containerId)).Trim().TrimStart('/')
    if (-not $containerName) {
        throw 'Docker devolvio un nombre de contenedor vacio.'
    }

    foreach ($database in $databases) {
        $databaseName = $database.Name
        $source = Join-Path $SnapshotDirectory $database.File
        $destination = '/tmp/' + $database.File

        $step = 'copiar-snapshot'
        Write-Host "Copiando $source para $databaseName"
        $null = Invoke-Docker -Arguments ($composeArguments + @('cp', $source, "postgres:$destination"))

        $step = 'restaurar-snapshot'
        Write-Host "Restaurando $databaseName con rol $($database.Role)"
        $null = Invoke-Docker -Arguments ($composeArguments + @(
            'exec', '-T', 'postgres', 'pg_restore', '-U', 'postgres', '-d', $databaseName,
            "--role=$($database.Role)", '--no-owner', '--no-privileges',
            '--single-transaction', '--exit-on-error', $destination
        ))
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
            $count = (Invoke-Docker -Arguments ($composeArguments + @(
                'exec', '-T', 'postgres', 'psql', '-X', '-U', 'postgres', '-d', $databaseName,
                '-At', '-v', 'ON_ERROR_STOP=1', '-c', "SELECT count(*) FROM public.$($check.Table);"
            ))).Trim()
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
        [Console]::Error.WriteLine('Los dumps contienen registros de publicaciones, operaciones o alojamientos externos. La linea base de alta inicial requiere los cuatro conteos en cero.')
        $exitCode = 3
    }
    else {
        Write-Host 'Restauracion completada. Linea base de alta inicial verificada.'
        $exitCode = 0
    }
}
catch {
    [Console]::Error.WriteLine("ERROR paso=$step base=$databaseName`: $($_.Exception.Message)")
    $exitCode = 1
}
finally {
    Write-Host "Proyecto Compose: $project"
    Write-Host "Contenedor PostgreSQL: $containerName"
    if ($containerId) { Write-Host "ID del contenedor: $containerId" }
    Write-Host 'Se conservan los recursos que Docker haya creado para este proyecto.'
    Write-Host "Inspeccion por etiqueta: docker ps -a --filter label=com.docker.compose.project=$project"
}

exit $exitCode

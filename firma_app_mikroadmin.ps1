$ErrorActionPreference = 'Stop'

$keyStoreDirectory = Join-Path $env:USERPROFILE '.gb-mikroadmin'
$keyStorePath = Join-Path $keyStoreDirectory 'gb-mikroadmin-release.keystore'

if (Test-Path $keyStorePath) {
    Write-Host "La llave ya existe en: $keyStorePath" -ForegroundColor Yellow
    Write-Host 'No se creara una nueva llave para no invalidar futuras actualizaciones.'
    exit 0
}

function Get-KeyToolPath {
    $candidates = @()

    $androidOpenJdk = 'C:\Program Files\Android\openjdk'
    if (Test-Path $androidOpenJdk) {
        $candidates += Get-ChildItem $androidOpenJdk -Recurse -Filter 'keytool.exe' -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending |
            Select-Object -ExpandProperty FullName
    }

    if ($env:JAVA_HOME) {
        $candidates += (Join-Path $env:JAVA_HOME 'bin\keytool.exe')
        $candidates += (Join-Path $env:JAVA_HOME 'keytool.exe')
    }

    $sdkRoot = 'C:\Program Files (x86)\Android\android-sdk'
    if (Test-Path $sdkRoot) {
        $candidates += Get-ChildItem $sdkRoot -Recurse -Filter 'keytool.exe' -ErrorAction SilentlyContinue |
            Select-Object -First 3 -ExpandProperty FullName
    }

    $onPath = Get-Command keytool -ErrorAction SilentlyContinue
    if ($onPath) {
        $candidates += $onPath.Source
    }

    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) {
            return $candidate
        }
    }

    return $null
}

$keytool = Get-KeyToolPath
if (-not $keytool) {
    throw 'No se encontro keytool. Instala un JDK (por ejemplo el que incluye Android Studio) y vuelve a intentarlo.'
}

New-Item -ItemType Directory -Path $keyStoreDirectory -Force | Out-Null

Write-Host 'Creando llave de firma para GB MikroAdmin...' -ForegroundColor Cyan
& $keytool -genkeypair -v `
    -keystore $keyStorePath `
    -alias 'gb-mikroadmin' `
    -keyalg RSA `
    -keysize 2048 `
    -validity 10000

if ($LASTEXITCODE -ne 0) {
    throw 'No se pudo crear la llave de firma.'
}

Write-Host "Llave creada correctamente en: $keyStorePath" -ForegroundColor Green
Write-Host 'Guarda el archivo y su contrasena en un lugar privado y no los subas a GitHub.' -ForegroundColor Yellow
Write-Host 'Siguiente paso: ejecuta guardar-contrasena.ps1 (o 01-crear-firma.cmd de nuevo no hara nada).' -ForegroundColor Yellow

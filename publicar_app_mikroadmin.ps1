param(
    [ValidateSet('Patch', 'Minor', 'Major')]
    [string]$ReleaseType = 'Patch',

    [string]$KeyStorePassword,

    [string]$Version,

    [switch]$SkipTests,

    [switch]$SkipUpload
)

$ErrorActionPreference = 'Stop'

$repositoryPath = $PSScriptRoot
$projectPath = Join-Path $repositoryPath 'src\GB.MikroAdmin\GB.MikroAdmin.csproj'
$testsPath = Join-Path $repositoryPath 'tests\GB.MikroAdmin.Tests\GB.MikroAdmin.Tests.csproj'
$keyStoreDirectory = Join-Path $env:USERPROFILE '.gb-mikroadmin'
$keyStorePath = Join-Path $keyStoreDirectory 'gb-mikroadmin-release.keystore'
$passwordFile = Join-Path $keyStoreDirectory 'CONTRASENA.txt'
$keyAlias = 'gb-mikroadmin'
$gitHubRepository = 'bit94/GB_MikroAdmin'

if (-not (Test-Path $projectPath)) {
    throw "No se encontro el proyecto en: $projectPath"
}

if (-not (Test-Path $keyStorePath)) {
    throw 'No existe la llave de firma. Ejecuta primero 01-crear-firma.cmd y guarda su contrasena.'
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

function Get-NextDisplayVersion([string]$currentVersion, [string]$type) {
    $parts = $currentVersion.Trim().Split('.')
    $invalidPart = $parts | Where-Object { $_ -notmatch '^\d+$' }
    if ($parts.Count -lt 2 -or $parts.Count -gt 3 -or $null -ne $invalidPart) {
        throw "ApplicationDisplayVersion no tiene un formato valido: $currentVersion"
    }

    [int]$major = $parts[0]
    [int]$minor = $parts[1]
    [int]$patch = if ($parts.Count -eq 3) { [int]$parts[2] } else { 0 }

    switch ($type) {
        'Major' { $major++; $minor = 0; $patch = 0 }
        'Minor' { $minor++; $patch = 0 }
        default { $patch++ }
    }

    return "$major.$minor.$patch"
}

# ---------------------------------------------------------------------------
#  Obtener la contrasena de firma.
#
#  Orden de precedencia:
#    1. Argumento -KeyStorePassword
#    2. Variable de entorno GB_KEYSTORE_PASS
#    3. Archivo ~/.gb-mikroadmin/CONTRASENA.txt
#    4. Prompt interactivo (ultimo recurso)
# ---------------------------------------------------------------------------
function Get-KeyStorePassword {
    if ($script:KeyStorePassword) {
        return $script:KeyStorePassword
    }

    if ($env:GB_KEYSTORE_PASS) {
        return $env:GB_KEYSTORE_PASS
    }

    if (Test-Path $passwordFile) {
        Write-Host "Usando contrasena guardada en: $passwordFile" -ForegroundColor Cyan
        return (Get-Content $passwordFile -Raw).Trim()
    }

    Write-Host 'No se encontro contrasena guardada. Se solicitara manualmente.' -ForegroundColor Yellow
    $secure = Read-Host 'Contrasena de la llave de firma' -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
}

# ---------------------------------------------------------------------------
#  Valida la contrasena y el alias ANTES de compilar y de tocar el .csproj.
# ---------------------------------------------------------------------------
function Test-KeyStorePassword([string]$password) {
    $keytool = Get-KeyToolPath
    if (-not $keytool) {
        Write-Host 'Aviso: no se encontro keytool; se omite la validacion previa.' -ForegroundColor Yellow
        return $true
    }

    Write-Host 'Validando la contrasena contra la llave de firma...' -ForegroundColor Cyan

    $tempOut = [IO.Path]::GetTempFileName()
    try {
        & $keytool -list `
            -keystore $keyStorePath `
            -alias $keyAlias `
            -storepass $password 2>&1 | Out-File -FilePath $tempOut -Encoding UTF8

        if ($LASTEXITCODE -eq 0) {
            Write-Host 'Contrasena correcta.' -ForegroundColor Green
            return $true
        }

        Write-Host 'La contrasena NO es valida para esta llave de firma.' -ForegroundColor Red
        Write-Host "Detalle de keytool (archivo: $tempOut):" -ForegroundColor DarkGray
        Get-Content $tempOut | ForEach-Object { Write-Host "  $_" -ForegroundColor DarkGray }
        return $false
    }
    finally {
        if ($LASTEXITCODE -eq 0 -and (Test-Path $tempOut)) {
            Remove-Item $tempOut -Force -ErrorAction SilentlyContinue
        }
    }
}

# ---------------------------------------------------------------------------
#  Publica el APK en GitHub Releases del repositorio publico.
#
#  Requisitos, una sola vez:
#      winget install --id GitHub.cli
#      gh auth login
#
#  Si el release del tag no existe, se crea; si ya existe, se reemplaza el
#  APK. El archivo se sube siempre con el nombre GB-MikroAdmin.apk para que
#  el enlace de descarga de la ultima version no cambie:
#      https://github.com/bit94/GB_MikroAdmin/releases/latest/download/GB-MikroAdmin.apk
# ---------------------------------------------------------------------------
function Publish-GitHubRelease([string]$apkPath, [string]$tag, [string]$displayVersion) {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        Write-Host 'El APK NO se subio: no se encontro GitHub CLI (gh).' -ForegroundColor Yellow
        Write-Host '  Instalar una sola vez:  winget install --id GitHub.cli' -ForegroundColor Yellow
        Write-Host '  Iniciar sesion:         gh auth login' -ForegroundColor Yellow
        return
    }

    Push-Location $repositoryPath
    $previousErrorAction = $ErrorActionPreference
    # Las salidas de diagnostico de gh no deben abortar el script.
    $ErrorActionPreference = 'Continue'
    try {
        $null = gh auth status 2>&1
        if ($LASTEXITCODE -ne 0) {
            Write-Host 'El APK NO se subio: GitHub CLI no tiene sesion iniciada.' -ForegroundColor Yellow
            Write-Host '  Iniciar sesion una sola vez:  gh auth login' -ForegroundColor Yellow
            return
        }

        $releaseExists = $false
        $null = gh release view $tag --repo $gitHubRepository --json tagName 2>&1
        if ($LASTEXITCODE -eq 0) {
            $releaseExists = $true
        }

        if ($releaseExists) {
            Write-Host "Actualizando el APK en el release $tag..." -ForegroundColor Cyan
            $null = gh release upload $tag $apkPath --repo $gitHubRepository --clobber 2>&1
        }
        else {
            $notes = @"
Descarga el APK y abrelo en el telefono para instalar la app o actualizarla. Requiere Android 8.0 o superior.

Si tienes instalada una version de depuracion (Debug), desinstalala antes de instalar esta version firmada.
"@
            Write-Host "Creando el release $tag en GitHub..." -ForegroundColor Cyan
            $null = gh release create $tag $apkPath --repo $gitHubRepository `
                --title "Mikro Admin v$displayVersion" `
                --notes $notes 2>&1
        }

        if ($LASTEXITCODE -ne 0) {
            Write-Host 'Fallo la publicacion del APK en GitHub Releases.' -ForegroundColor Yellow
            return
        }

        $releaseUrl = gh release view $tag --repo $gitHubRepository --json url --jq '.url' 2>$null
        $downloadUrl = "https://github.com/$gitHubRepository/releases/latest/download/GB-MikroAdmin.apk"
        Write-Host "Release: $releaseUrl" -ForegroundColor Green
        Write-Host "Descarga directa: $downloadUrl" -ForegroundColor Green
    }
    finally {
        $ErrorActionPreference = $previousErrorAction
        Pop-Location
    }
}

$originalProject = [IO.File]::ReadAllText($projectPath)
$displayMatch = [regex]::Match($originalProject, '<ApplicationDisplayVersion>\s*([^<]+?)\s*</ApplicationDisplayVersion>')
$codeMatch = [regex]::Match($originalProject, '<ApplicationVersion>\s*(\d+)\s*</ApplicationVersion>')

if (-not $displayMatch.Success -or -not $codeMatch.Success) {
    throw 'No se encontraron ApplicationDisplayVersion y ApplicationVersion en el proyecto.'
}

$currentDisplayVersion = $displayMatch.Groups[1].Value
$currentApplicationVersion = [int]$codeMatch.Groups[1].Value

if ($Version) {
    if ($Version -notmatch '^\d+\.\d+(\.\d+)?$') {
        throw "La version indicada no es valida: $Version (usa 1.2.3)."
    }
    $nextDisplayVersion = $Version
    if ($Version -eq $currentDisplayVersion) {
        $nextApplicationVersion = $currentApplicationVersion
    }
    else {
        $nextApplicationVersion = $currentApplicationVersion + 1
    }
}
else {
    $nextDisplayVersion = Get-NextDisplayVersion $currentDisplayVersion $ReleaseType
    $nextApplicationVersion = $currentApplicationVersion + 1
}

$releaseTag = "v$nextDisplayVersion"
$updatedProject = [regex]::Replace($originalProject, '<ApplicationDisplayVersion>\s*[^<]+?\s*</ApplicationDisplayVersion>', "<ApplicationDisplayVersion>$nextDisplayVersion</ApplicationDisplayVersion>", 1)
$updatedProject = [regex]::Replace($updatedProject, '<ApplicationVersion>\s*\d+\s*</ApplicationVersion>', "<ApplicationVersion>$nextApplicationVersion</ApplicationVersion>", 1)

# La contrasena se obtiene y valida ANTES de tocar el .csproj.
$password = Get-KeyStorePassword

if (-not (Test-KeyStorePassword $password)) {
    throw 'Contrasena de firma incorrecta. No se modifico la version del proyecto.'
}

Write-Host "Version: $currentDisplayVersion ($currentApplicationVersion) -> $nextDisplayVersion ($nextApplicationVersion)" -ForegroundColor Cyan
[IO.File]::WriteAllText($projectPath, $updatedProject, [Text.UTF8Encoding]::new($false))

$published = $false
$previousKeyPass = $env:AndroidSigningKeyPass
$previousStorePass = $env:AndroidSigningStorePass
$previousJavaHome = $env:JAVA_HOME

try {
    # -----------------------------------------------------------------------
    #  La contrasena se pasa por VARIABLE DE ENTORNO, no como argumento -p:.
    #  Asi llega intacta a apksigner aunque contenga %, &, ;, $, ^ o espacios.
    # -----------------------------------------------------------------------
    $env:AndroidSigningKeyPass = $password
    $env:AndroidSigningStorePass = $password

    $keytool = Get-KeyToolPath
    if ($keytool) {
        $javaHome = Split-Path (Split-Path $keytool -Parent) -Parent
        if (Test-Path (Join-Path $javaHome 'bin\java.exe')) {
            $env:JAVA_HOME = $javaHome
        }
    }

    Push-Location $repositoryPath
    try {
        if (-not $SkipTests) {
            Write-Host 'Ejecutando pruebas...' -ForegroundColor Cyan
            dotnet test $testsPath -p:TreatWarningsAsErrors=true --nologo
            if ($LASTEXITCODE -ne 0) {
                throw 'Las pruebas fallaron. No se genero el APK.'
            }
        }

        Write-Host 'Generando APK Release firmado...' -ForegroundColor Cyan
        # NU1102: el paquete Android 36.1.2 agrega el RID del host (win-x64) al
        # publicar y pide Mono.win-x64, que no se publica desde .NET 9.
        dotnet publish $projectPath `
            -f net10.0-android `
            -c Release `
            -p:AndroidPackageFormats=apk `
            -p:AndroidKeyStore=true `
            "-p:AndroidSigningKeyStore=$keyStorePath" `
            "-p:AndroidSigningKeyAlias=$keyAlias" `
            -p:UseDefaultPublishRuntimeIdentifier=false `
            -p:EmbedAssembliesIntoApk=true `
            -p:TreatWarningsAsErrors=true

        if ($LASTEXITCODE -ne 0) {
            throw @'
La publicacion fallo.

Si arriba aparece MSB6006 / "java.exe salio con el codigo 2", la causa casi
siempre esta en el bloque "Failed to load signer". Busca la linea que empieza
con "Caused by:" y compara:

  keystore password was incorrect  -> la contrasena no coincide con la llave
  alias ... does not exist         -> el alias no es "gb-mikroadmin"
  Keystore was tampered ...        -> la llave esta danada

La version del proyecto ya fue restaurada automaticamente.
'@
        }
        $published = $true
    }
    finally {
        Pop-Location
    }
}
finally {
    $env:AndroidSigningKeyPass = $previousKeyPass
    $env:AndroidSigningStorePass = $previousStorePass
    $env:JAVA_HOME = $previousJavaHome
    $password = $null

    if (-not $published) {
        [IO.File]::WriteAllText($projectPath, $originalProject, [Text.UTF8Encoding]::new($false))
    }
}

$publishDirectory = Join-Path $repositoryPath 'src\GB.MikroAdmin\bin\Release\net10.0-android\publish'
$searchDirectories = @($publishDirectory, (Join-Path $repositoryPath 'src\GB.MikroAdmin\bin\Release\net10.0-android'))
$signedApk = $null
foreach ($directory in $searchDirectories) {
    if (Test-Path $directory) {
        $signedApk = Get-ChildItem $directory -Filter '*-Signed.apk' |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
        if ($signedApk) {
            break
        }
    }
}

if ($null -eq $signedApk) {
    throw "No se encontro el APK firmado en: $publishDirectory"
}

$releaseApkDirectory = Join-Path $repositoryPath 'artifacts'
New-Item -ItemType Directory -Path $releaseApkDirectory -Force | Out-Null
$releaseApkPath = Join-Path $releaseApkDirectory 'GB-MikroAdmin.apk'
Copy-Item $signedApk.FullName $releaseApkPath -Force

Write-Host "APK generado correctamente: $releaseApkPath" -ForegroundColor Green

if ($SkipUpload) {
    Write-Host 'Subida omitida (-SkipUpload). El APK quedo en disco, subelo cuando quieras.' -ForegroundColor Yellow
}
else {
    Publish-GitHubRelease -apkPath $releaseApkPath -tag $releaseTag -displayVersion $nextDisplayVersion
}

Write-Host 'Recuerda commitear el cambio de version en Git (commit y push) para que quede registrado.' -ForegroundColor Yellow

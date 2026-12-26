# ============================================================================
#  Guarda la contrasena del keystore en un archivo local protegido.
# ----------------------------------------------------------------------------
#  Ejecuta esto UNA VEZ despues de crear la firma. Despues, 02-publicar-apk.cmd
#  ya no te pedira la contrasena.
#
#  Uso:  powershell -ExecutionPolicy Bypass -File guardar-contrasena.ps1
# ============================================================================

$ErrorActionPreference = 'Stop'

$keyStoreDirectory = Join-Path $env:USERPROFILE '.gb-mikroadmin'
$keyStorePath = Join-Path $keyStoreDirectory 'gb-mikroadmin-release.keystore'
$passwordFile = Join-Path $keyStoreDirectory 'CONTRASENA.txt'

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

Write-Host ''
Write-Host '=============================================================' -ForegroundColor Cyan
Write-Host ' Guardar contrasena del keystore - GB MikroAdmin' -ForegroundColor Cyan
Write-Host '=============================================================' -ForegroundColor Cyan
Write-Host ''

if (-not (Test-Path $keyStorePath)) {
    throw "No existe el keystore en: $keyStorePath. Ejecuta 01-crear-firma.cmd primero."
}

$keytool = Get-KeyToolPath
if (-not $keytool) {
    throw 'No se encontro keytool para validar la contrasena.'
}

if (Test-Path $passwordFile) {
    Write-Host "Ya existe un archivo de contrasena en:" -ForegroundColor Yellow
    Write-Host "  $passwordFile" -ForegroundColor Yellow
    $overwrite = Read-Host 'Deseas reemplazarlo? (s/N)'
    if ($overwrite -notmatch '^[sS]') {
        Write-Host 'Sin cambios.' -ForegroundColor Cyan
        exit 0
    }
}

Write-Host 'Escribe la contrasena del keystore (no se mostrara).'
Write-Host 'Se VALIDARA contra el keystore antes de guardarla.'
Write-Host ''
$securePass = Read-Host '  Contrasena' -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($securePass)
$plainPass = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)

Write-Host ''
Write-Host 'Validando contra el keystore...' -ForegroundColor Cyan
$result = & $keytool -list -keystore $keyStorePath -storepass $plainPass 2>&1 | Out-String

if ($LASTEXITCODE -ne 0 -or $result -match 'password was incorrect|incorrecta|Keystore was tampered') {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    Write-Host ''
    Write-Host '  CONTRASENA INCORRECTA. No se guardo nada.' -ForegroundColor Red
    Write-Host '  Revisa mayusculas/minusculas y caracteres como 0/O, 1/l/I.' -ForegroundColor Red
    exit 1
}

if ($result -notmatch 'gb-mikroadmin') {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    Write-Host '  No se encontro el alias gb-mikroadmin en el keystore.' -ForegroundColor Red
    Write-Host $result
    exit 1
}

# Guardar con permisos restringidos al usuario actual
[IO.File]::WriteAllText($passwordFile, $plainPass, [Text.UTF8Encoding]::new($false))
[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)

Write-Host '  Contrasena VALIDADA y guardada.' -ForegroundColor Green
Write-Host ''

# Restringir permisos: solo el usuario actual puede leer el archivo
try {
    $acl = Get-Acl $passwordFile
    $acl.SetAccessRuleProtection($true, $false)
    $rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
        [System.Security.Principal.WindowsIdentity]::GetCurrent().Name,
        'FullControl',
        'Allow')
    $acl.SetAccessRule($rule)
    Set-Acl $passwordFile $acl
    Write-Host '  Permisos restringidos a tu usuario.' -ForegroundColor Green
}
catch {
    Write-Host '  No se pudieron restringir los permisos automaticamente.' -ForegroundColor Yellow
    Write-Host '  Restringe el acceso manualmente a la carpeta ~/.gb-mikroadmin.' -ForegroundColor Yellow
}

Write-Host ''
Write-Host '=============================================================' -ForegroundColor Cyan
Write-Host ' Listo.' -ForegroundColor Green
Write-Host '=============================================================' -ForegroundColor Cyan
Write-Host ''
Write-Host '  Archivo : ' -NoNewline; Write-Host $passwordFile -ForegroundColor Cyan
Write-Host ''
Write-Host '  IMPORTANTE:' -ForegroundColor Yellow
Write-Host '   - Esta carpeta NO debe subirse a GitHub.'
Write-Host '   - Si pierdes el keystore Y esta contrasena, no podras actualizar la app.'
Write-Host '   - Haz respaldo de ambos en un lugar seguro (gestor de contrasenas).'
Write-Host ''

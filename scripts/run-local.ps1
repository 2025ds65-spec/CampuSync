param(
    [switch]$ListenOnLan,
    [switch]$UseUserSecrets
)

$ErrorActionPreference = 'Stop'

$previousSmtpHost = $env:CAMPUSSYNC_SMTP_HOST
$previousSmtpPort = $env:CAMPUSSYNC_SMTP_PORT
$previousSmtpUsername = $env:CAMPUSSYNC_SMTP_USERNAME
$previousSmtpPassword = $env:CAMPUSSYNC_SMTP_PASSWORD
$previousSmtpFrom = $env:CAMPUSSYNC_SMTP_FROM
$previousConnectionString = $env:ConnectionStrings__CampusSync
$previousAspNetCoreEnvironment = $env:ASPNETCORE_ENVIRONMENT
$previousAdminEmail = $env:CAMPUSSYNC_BOOTSTRAP_ADMIN_EMAIL
$previousAdminPassword = $env:CAMPUSSYNC_BOOTSTRAP_ADMIN_PASSWORD

function ConvertFrom-SecurePrompt {
    param([System.Security.SecureString]$Value)

    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    }
}

function Escape-ConnectionStringValue {
    param([string]$Value)

    return $Value.Replace("'", "''")
}

function Test-SavedCampusSyncConnectionString {
    if ([string]::IsNullOrWhiteSpace($env:APPDATA)) {
        return $false
    }

    $secretFile = Join-Path $env:APPDATA (
        'Microsoft\UserSecrets\CampusSync.Api-LocalDevelopment\secrets.json'
    )
    if (-not (Test-Path -LiteralPath $secretFile)) {
        return $false
    }

    try {
        $secrets = Get-Content -LiteralPath $secretFile -Raw | ConvertFrom-Json
        $connectionString = $secrets.'ConnectionStrings:CampusSync'
        if ([string]::IsNullOrWhiteSpace([string]$connectionString) -and
            $null -ne $secrets.ConnectionStrings) {
            $connectionString = $secrets.ConnectionStrings.CampusSync
        }
        return -not [string]::IsNullOrWhiteSpace([string]$connectionString)
    }
    catch {
        return $false
    }
}

try {
    $env:ASPNETCORE_ENVIRONMENT = 'Development'

    if ([string]::IsNullOrWhiteSpace($env:ConnectionStrings__CampusSync) -and
        -not $UseUserSecrets -and
        -not (Test-SavedCampusSyncConnectionString)) {
        $databaseUser = Read-Host 'PostgreSQL username [postgres]'
        if ([string]::IsNullOrWhiteSpace($databaseUser)) {
            $databaseUser = 'postgres'
        }
        $databasePassword = ConvertFrom-SecurePrompt (
            Read-Host 'PostgreSQL password' -AsSecureString
        )
        $escapedUser = Escape-ConnectionStringValue $databaseUser
        $escapedPassword = Escape-ConnectionStringValue $databasePassword
        $env:ConnectionStrings__CampusSync = (
            'Host=localhost;Port=5432;Database=campus_sync;' +
            "Username='$escapedUser';Password='$escapedPassword'"
        )
        $databasePassword = $null
        $escapedPassword = $null
    }

    $listenUrl = if ($ListenOnLan) { 'http://0.0.0.0:5076' } else { 'http://localhost:5076' }
    dotnet run --no-launch-profile --project 'server\CampusSync.Api.csproj' -- --urls $listenUrl
    if ($LASTEXITCODE -ne 0) {
        throw "CampusSync API exited with code $LASTEXITCODE."
    }
}
finally {
    if ($null -eq $previousConnectionString) {
        Remove-Item Env:ConnectionStrings__CampusSync -ErrorAction SilentlyContinue
    } else {
        $env:ConnectionStrings__CampusSync = $previousConnectionString
    }
    if ($null -eq $previousAspNetCoreEnvironment) {
        Remove-Item Env:ASPNETCORE_ENVIRONMENT -ErrorAction SilentlyContinue
    } else {
        $env:ASPNETCORE_ENVIRONMENT = $previousAspNetCoreEnvironment
    }
    if ($null -eq $previousAdminEmail) {
        Remove-Item Env:CAMPUSSYNC_BOOTSTRAP_ADMIN_EMAIL -ErrorAction SilentlyContinue
    } else {
        $env:CAMPUSSYNC_BOOTSTRAP_ADMIN_EMAIL = $previousAdminEmail
    }
    if ($null -eq $previousAdminPassword) {
        Remove-Item Env:CAMPUSSYNC_BOOTSTRAP_ADMIN_PASSWORD -ErrorAction SilentlyContinue
    } else {
        $env:CAMPUSSYNC_BOOTSTRAP_ADMIN_PASSWORD = $previousAdminPassword
    }
    if ($null -eq $previousSmtpHost) {
        Remove-Item Env:CAMPUSSYNC_SMTP_HOST -ErrorAction SilentlyContinue
    } else {
        $env:CAMPUSSYNC_SMTP_HOST = $previousSmtpHost
    }
    if ($null -eq $previousSmtpPort) {
        Remove-Item Env:CAMPUSSYNC_SMTP_PORT -ErrorAction SilentlyContinue
    } else {
        $env:CAMPUSSYNC_SMTP_PORT = $previousSmtpPort
    }
    if ($null -eq $previousSmtpUsername) {
        Remove-Item Env:CAMPUSSYNC_SMTP_USERNAME -ErrorAction SilentlyContinue
    } else {
        $env:CAMPUSSYNC_SMTP_USERNAME = $previousSmtpUsername
    }
    if ($null -eq $previousSmtpPassword) {
        Remove-Item Env:CAMPUSSYNC_SMTP_PASSWORD -ErrorAction SilentlyContinue
    } else {
        $env:CAMPUSSYNC_SMTP_PASSWORD = $previousSmtpPassword
    }
    if ($null -eq $previousSmtpFrom) {
        Remove-Item Env:CAMPUSSYNC_SMTP_FROM -ErrorAction SilentlyContinue
    } else {
        $env:CAMPUSSYNC_SMTP_FROM = $previousSmtpFrom
    }
}

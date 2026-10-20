param([int]$ApiPort = 5089, [switch]$Browser)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$container = 'minichat-ui-' + [Guid]::NewGuid().ToString('N')
$server = $null
$variables = @('POSTGRES_PASSWORD', 'ConnectionStrings__MiniChat', 'Jwt__SigningKeyBase64', 'ASPNETCORE_ENVIRONMENT', 'ASPNETCORE_URLS', 'VITE_API_BASE_URL', 'API_PROXY_TARGET', 'Cors__AllowedOrigins__0')
$previous = @{}
foreach ($key in $variables) { $previous[$key] = [Environment]::GetEnvironmentVariable($key) }
Push-Location $root
try {
    $env:POSTGRES_PASSWORD = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    docker run --detach --name $container --env POSTGRES_PASSWORD --env POSTGRES_USER=minichat --env POSTGRES_DB=minichat_test --publish 127.0.0.1::5432 postgres:18.3-bookworm | Out-Null
    if ($LASTEXITCODE) { throw 'Cannot start isolated PostgreSQL' }
    $port = (docker inspect --format '{{(index (index .NetworkSettings.Ports "5432/tcp") 0).HostPort}}' $container).Trim()
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        docker exec $container pg_isready -U minichat -d minichat_test *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 1
    }
    if (!$ready) { throw 'PostgreSQL did not become ready' }
    $env:ConnectionStrings__MiniChat = "Host=127.0.0.1;Port=$port;Database=minichat_test;Username=minichat;Password=$env:POSTGRES_PASSWORD"
    $env:Jwt__SigningKeyBase64 = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $env:Cors__AllowedOrigins__0 = 'http://localhost:5174'
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:ASPNETCORE_URLS = "http://127.0.0.1:$ApiPort"
    $env:VITE_API_BASE_URL = $env:ASPNETCORE_URLS
    dotnet tool restore
    if ($LASTEXITCODE) { throw 'Tool restore failed' }
    dotnet build backend/MiniChat.slnx -c Release
    if ($LASTEXITCODE) { throw 'Backend build failed' }
    dotnet ef database update --project backend/src/MiniChat.Infrastructure --startup-project backend/src/MiniChat.Infrastructure --configuration Release --no-build
    if ($LASTEXITCODE) { throw 'Migration failed' }
    $apiFolder = Join-Path $root 'backend/src/MiniChat.Api'
    $server = Start-Process dotnet -ArgumentList 'bin/Release/net10.0/MiniChat.Api.dll' -WorkingDirectory $apiFolder -WindowStyle Hidden -PassThru
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        if ($server.HasExited) { throw 'Backend process exited' }
        try {
            $response = Invoke-WebRequest "$env:VITE_API_BASE_URL/health/ready" -TimeoutSec 2
            if ($response.StatusCode -eq 200) { $ready = $true; break }
        } catch { Start-Sleep -Seconds 1 }
    }
    if (!$ready) { throw 'Backend readiness failed' }
    Push-Location frontend
    try {
        if ($Browser) {
            $env:API_PROXY_TARGET = $env:VITE_API_BASE_URL
            $env:VITE_API_BASE_URL = ''
            npm.cmd exec playwright -- test
        } else { npm.cmd exec vitest -- run --config vitest.live.config.ts }
        if ($LASTEXITCODE) { throw 'Live room UI tests failed' }
    } finally { Pop-Location }
} finally {
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id }
    docker rm --force --volumes $container | Out-Null
    foreach ($key in $variables) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    Pop-Location
}

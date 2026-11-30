# Roda o Inovabens no computador, com o código atual da pasta (dotnet run) e o banco local no Docker.
#
#   .\rodar-local.ps1                  -> http://localhost:5051 e abre o navegador
#   .\rodar-local.ps1 -Porta 5070      -> outra porta
#   .\rodar-local.ps1 -SemNavegador    -> não abre o navegador
#
# Ctrl+C encerra o sistema (o banco continua no Docker; para parar: docker compose stop db).
# Se o PowerShell bloquear scripts: powershell -ExecutionPolicy Bypass -File .\rodar-local.ps1
param(
    [int]$Porta = 5051,
    [switch]$SemNavegador
)

$ErrorActionPreference = 'Stop'
$raiz = $PSScriptRoot
$projeto = Join-Path $raiz 'dotnet\src\Inovabens.Web'

function Escrever([string]$texto) { Write-Host "==> $texto" -ForegroundColor Cyan }

# 1. Docker ligado (o banco roda nele)
docker info *> $null
if ($LASTEXITCODE -ne 0) {
    $docker = 'C:\Program Files\Docker\Docker\Docker Desktop.exe'
    if (-not (Test-Path $docker)) { throw 'Docker Desktop não encontrado. Instale ou abra o Docker e rode de novo.' }
    Escrever 'Iniciando o Docker Desktop (pode levar 1 minuto)...'
    Start-Process $docker
    $pronto = $false
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 3
        docker info *> $null
        if ($LASTEXITCODE -eq 0) { $pronto = $true; break }
    }
    if (-not $pronto) { throw 'O Docker não respondeu em 3 minutos. Abra o Docker Desktop e rode de novo.' }
}

# 2. Banco local (PostgreSQL do docker-compose.yml), esperando ficar pronto
Escrever 'Subindo o banco local...'
$env:COMPOSE_IGNORE_ORPHANS = 'True' # há containers de outras versões no mesmo projeto: só avisaria
Push-Location $raiz
try { docker compose up -d db | Out-Null } finally { Pop-Location }
$pronto = $false
for ($i = 0; $i -lt 30; $i++) {
    docker exec inovabens-db-1 pg_isready -q -U inovabens *> $null
    if ($LASTEXITCODE -eq 0) { $pronto = $true; break }
    Start-Sleep -Seconds 2
}
if (-not $pronto) { throw 'O banco não ficou pronto. Veja: docker compose logs db' }

# 3. Porta livre: o container antigo "inovabens-app-1" (versão empacotada no Docker) usa a 5051
$ocupada = Get-NetTCPConnection -LocalPort $Porta -State Listen -ErrorAction SilentlyContinue
if ($ocupada) {
    $app = docker ps --filter 'name=^inovabens-app-1$' --format '{{.Ports}}'
    if ($app -match ":$Porta->") {
        Escrever "Parando o container inovabens-app-1, que ocupa a porta $Porta (versão antiga do Docker)..."
        docker stop inovabens-app-1 | Out-Null
    } else {
        throw "A porta $Porta já está em uso por outro programa. Use outra: .\rodar-local.ps1 -Porta 5070"
    }
}

# 4. Abre o navegador quando o sistema responder (em segundo plano, enquanto o dotnet compila e sobe)
$url = "http://localhost:$Porta"
if (-not $SemNavegador) {
    Start-Job -ArgumentList $url -ScriptBlock {
        param($url)
        for ($i = 0; $i -lt 120; $i++) {
            try {
                $r = Invoke-WebRequest "$url/api/v1/health" -UseBasicParsing -TimeoutSec 2
                if ($r.StatusCode -eq 200) { Start-Process $url; return }
            } catch { }
            Start-Sleep -Seconds 2
        }
    } | Out-Null
}

# 5. Sistema com o código atual (Development: configurações de appsettings.Development.json)
Escrever "Compilando e iniciando o Inovabens em $url  (Ctrl+C para parar)"
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = $url
dotnet run --project $projeto --no-launch-profile

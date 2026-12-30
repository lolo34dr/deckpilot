#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$SendTest,
    [ValidateRange(1024, 65535)]
    [int]$Port = 5094
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$dotnet = (Get-Command dotnet -CommandType Application).Source
$relay = Join-Path $PSScriptRoot 'DeckPilot.FeedbackRelay.csproj'
$app = Join-Path $root 'src\DeckPilot.Windows\DeckPilot.Windows.csproj'
$baseUrl = "http://127.0.0.1:$Port"
$feedbackUrl = "$baseUrl/feedback"

Push-Location $root
try {
    & $dotnet build $relay --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Compilation du relais impossible.' }
    if (-not $SendTest) {
        & $dotnet build $app --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Compilation de DeckPilot impossible.' }
    }

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $Port)
    try { $listener.Start() }
    catch { throw "Le port $Port est occupe. Choisis un autre port avec -Port." }
    finally { $listener.Stop() }

    $secret = Read-Host 'Colle le webhook Discord' -AsSecureString
    $relayDll = Join-Path $PSScriptRoot 'bin\Debug\net8.0\DeckPilot.FeedbackRelay.dll'
    $startInfo = [Diagnostics.ProcessStartInfo]::new($dotnet, ('"{0}" --urls {1}' -f $relayDll, $baseUrl))
    $startInfo.UseShellExecute = $false
    $startInfo.EnvironmentVariables['DECKPILOT_DISCORD_WEBHOOK'] = [pscredential]::new('webhook', $secret).GetNetworkCredential().Password
    try { $process = [Diagnostics.Process]::Start($startInfo) }
    finally {
        $startInfo.EnvironmentVariables.Remove('DECKPILOT_DISCORD_WEBHOOK')
        $secret.Dispose()
    }

    try {
        $ready = $false
        for ($attempt = 0; $attempt -lt 20; $attempt++) {
            if ($process.HasExited) { throw 'Le relais a quitte. Verifie son message et le webhook saisi.' }
            try {
                $health = Invoke-WebRequest -UseBasicParsing -Uri "$baseUrl/health" -TimeoutSec 1
                if ($health.StatusCode -eq 204) { $ready = $true; break }
            }
            catch { Start-Sleep -Milliseconds 250 }
        }
        if (-not $ready) { throw 'Le relais ne repond pas.' }

        if ($SendTest) {
            $body = @{
                type = 'bug'
                installationId = [guid]::NewGuid().ToString('D')
                diagnostics = 'Exemple de rapport de diagnostic. Ce fichier ne contient aucune donnee du PC.'
                title = '[TEST] Retour depuis DeckPilot'
                description = 'Signalement fictif pour verifier la reception des retours dans ce salon.'
            } | ConvertTo-Json -Compress
            $response = Invoke-WebRequest -UseBasicParsing -Uri $feedbackUrl -Method Post -ContentType 'application/json' -Body $body -TimeoutSec 15
            if ($response.StatusCode -ne 204) { throw "Reponse inattendue du relais : $($response.StatusCode)." }
            Write-Host 'Discord a confirme la reception du message de test.'
        }
        else {
            $exe = Join-Path $root 'src\DeckPilot.Windows\bin\Debug\net8.0-windows10.0.19041.0\DeckPilot.exe'
            $appInfo = [Diagnostics.ProcessStartInfo]::new($exe)
            $appInfo.UseShellExecute = $false
            $appInfo.EnvironmentVariables.Remove('DECKPILOT_DISCORD_WEBHOOK')
            $appInfo.EnvironmentVariables['DECKPILOT_FEEDBACK_URL'] = $feedbackUrl
            $appProcess = [Diagnostics.Process]::Start($appInfo)
            try { $appProcess.WaitForExit() }
            finally { $appProcess.Dispose() }
        }
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -ErrorAction SilentlyContinue }
        $process.Dispose()
    }
}
finally { Pop-Location }

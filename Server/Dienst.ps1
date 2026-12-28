#Requires -RunAsAdministrator
param([string]$Paketordner, [switch]$Entfernen, [ValidateSet('An','Aus')][string]$InternetFirewall)
$ErrorActionPreference = 'Stop'
$service = 'LANlib'
$rule = 'LANlib-Server-8743'
$internetRule = 'LANlib-Internet-8745'
if ($InternetFirewall) {
    if ($Entfernen -or $Paketordner) { throw 'Firewall separat konfigurieren.' }
    if ($InternetFirewall -eq 'Aus') {
        Get-NetFirewallRule -Name $internetRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        return
    }
    $worker = if (Get-Service $service -ErrorAction SilentlyContinue) {
        Join-Path $env:ProgramData 'LANlib\Server\Updates\Runtime\LANlib.Server.exe'
    } else {
        Join-Path $PSScriptRoot 'LANlib.Server.exe'
    }
    if (!(Test-Path -LiteralPath $worker -PathType Leaf)) { throw "LANlib-Programm fehlt: $worker" }
    $existing = Get-NetFirewallRule -Name $internetRule -ErrorAction SilentlyContinue
    if ($existing) {
        $app = $existing | Get-NetFirewallApplicationFilter
        $ports = $existing | Get-NetFirewallPortFilter
        if ($app.Program -eq $worker -and $ports.Protocol -eq 'TCP' -and ($ports.LocalPort -join ',') -eq '8745' -and
            $existing.Enabled -eq 'True' -and $existing.Direction -eq 'Inbound' -and
            $existing.Action -eq 'Allow' -and $existing.Profile -eq 'Private') { return }
        throw 'Regel weicht ab. Bitte LANlib-Internet-8745 in der Windows-Firewall kontrollieren.'
    }
    New-NetFirewallRule -Name $internetRule -DisplayName 'LANlib Internet (HTTPS)' -Program $worker -Direction Inbound -Action Allow -Protocol TCP -LocalPort 8745 -Profile Private
    return
}
if ($Entfernen) {
    if (Get-Service $service -ErrorAction SilentlyContinue) {
        Stop-Service $service
        & sc.exe delete $service
        if ($LASTEXITCODE) { throw 'Dienst konnte nicht entfernt werden.' }
    }
    Get-NetFirewallRule -Name $rule,"$rule-Discovery",$internetRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    return
}
if (Get-Service $service -ErrorAction SilentlyContinue) { throw 'Dienst bereits vorhanden.' }
$exe = Join-Path $PSScriptRoot 'LANlib.Server.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Server-EXE fehlt.' }
if (!(Test-Path -LiteralPath $Paketordner -PathType Container)) { throw 'Paketordner fehlt.' }
$path = (Get-Item -LiteralPath $Paketordner).FullName.TrimEnd('\')
if ($path -notmatch '^[A-Za-z]:\\.+') { throw 'Lokalen Unterordner angeben.' }
$data = New-Item -ItemType Directory -Force "$env:ProgramData\LANlib\Server"
& icacls.exe $data.FullName /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-19:(OI)(CI)M'
if ($LASTEXITCODE) { throw 'Dienstordner unzugänglich.' }
& icacls.exe $path /grant '*S-1-5-19:(OI)(CI)RX' '*S-1-5-19:(AD)' '*S-1-5-19:(CI)(IO)(WD,DC)'
if ($LASTEXITCODE) { throw 'Paketordner unzugänglich.' }
$feed = Join-Path $path 'lancade-github'
if (!(Test-Path -LiteralPath $feed)) { New-Item -ItemType Directory -Path $feed | Out-Null }
$feedInfo = Get-Item -LiteralPath $feed -Force
if (!$feedInfo.PSIsContainer -or ($feedInfo.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'lancade-github muss ein lokaler Unterordner sein.'
}
& icacls.exe $feed /grant '*S-1-5-19:(OI)(CI)M'
if ($LASTEXITCODE) { throw 'LANcade-Paketordner unzugänglich.' }
$imports = Join-Path $path 'imports'
if (!(Test-Path -LiteralPath $imports)) { New-Item -ItemType Directory -Path $imports | Out-Null }
$importsInfo = Get-Item -LiteralPath $imports -Force
if (!$importsInfo.PSIsContainer -or ($importsInfo.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'imports muss ein lokaler Unterordner sein.'
}
& icacls.exe $imports /grant '*S-1-5-19:(OI)(CI)M'
if ($LASTEXITCODE) { throw 'Importordner unzugänglich.' }
# Keep the service starter separate so the desktop EXE can be replaced while the service runs.
$starter = Join-Path $data.FullName 'LANlib.Service.exe'
Copy-Item -LiteralPath $exe -Destination $starter -Force
$command = '"{0}" "{1}" --service' -f $starter,$path
$account = New-Object System.Management.Automation.PSCredential('NT AUTHORITY\LocalService', (New-Object System.Security.SecureString))
New-Service -Name $service -BinaryPathName $command -Credential $account -StartupType Automatic -DisplayName 'LANlib Server'
try {
    Start-Service $service
    $worker = Join-Path $data.FullName 'Updates\Runtime\LANlib.Server.exe'
    New-NetFirewallRule -Name $rule -DisplayName 'LANlib Server' -Program $worker -Direction Inbound -Action Allow -Protocol TCP -LocalPort 8743 -RemoteAddress LocalSubnet -Profile Private
    New-NetFirewallRule -Name "$rule-Discovery" -DisplayName 'LANlib Serversuche' -Program $worker -Direction Inbound -Action Allow -Protocol UDP -LocalPort 8743 -RemoteAddress LocalSubnet -Profile Private
    for ($i=0; $i -lt 60 -and !(Test-Path "$data\Fingerprint.txt"); $i++) { Start-Sleep -Seconds 1 }
    if (Test-Path "$data\Fingerprint.txt") { Get-Content -LiteralPath "$data\Fingerprint.txt" }
    else { Write-Warning 'Start oder Pflichtupdate läuft. Siehe Fingerprint.txt und Updates\Runtime\Updatefehler.txt im Dienstordner.' }
} catch {
    Stop-Service $service -ErrorAction SilentlyContinue
    & sc.exe delete $service
    throw
}

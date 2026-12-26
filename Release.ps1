#requires -Version 7.2
param([switch]$Sign, [string]$Output = 'dist\Release')
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (Test-Path '.tools\dotnet\dotnet.exe') {
        $env:DOTNET_CLI_HOME = "$PSScriptRoot\.tools"
        $env:NUGET_PACKAGES = "$PSScriptRoot\.tools\packages"
        $env:PATH = "$PSScriptRoot\.tools\dotnet;" + $env:PATH
    }
    $version = ([xml](Get-Content 'Directory.Build.props' -Raw)).Project.PropertyGroup.Version
    $out = (New-Item -ItemType Directory -Force -Path $Output).FullName
    if ($Sign) {
        $key = [Security.Cryptography.CngKey]::Open('Realm667.LANlib.Release.v1')
        $signer = [Security.Cryptography.ECDsaCng]::new($key)
        if (!(Get-Content 'Core\Updates.cs' -Raw).Contains([Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo()))) {
            throw 'Der lokale Schlüssel passt nicht zum öffentlichen Prüfschlüssel.'
        }
    }
    foreach ($project in 'Client','Server') {
        $extra = @()
        if ($project -eq 'Server' -and $Sign) { $extra = @("-p:ClientBundle=$out\Client") }
        dotnet publish $project -c Release -r win-x64 --self-contained true -m:1 -o "$out\$project" @extra -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:UseSharedCompilation=false -p:NuGetAudit=false
        if ($LASTEXITCODE) { throw "Fehler beim Build von $project" }
        $file = if ($project -eq 'Server') {'LANlib.Server.exe'} else {'LANlib.exe'}
        $path = Join-Path "$out\$project" $file
        if ((Get-Item $path).VersionInfo.ProductVersion.Split('+')[0] -ne $version) { throw "Versionskonflikt $file" }
        if ($Sign) {
            $length = (Get-Item $path).Length
            $hash = (Get-FileHash $path -Algorithm SHA256).Hash
            $payload = [Text.Encoding]::UTF8.GetBytes("LANlib/1|$file|$version|$length|$hash")
            $signature = $signer.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256)
            [ordered]@{name=$file;version=$version;size=$length;sha256=$hash;signature=[Convert]::ToBase64String($signature)} |
                ConvertTo-Json | Set-Content -LiteralPath "$path.json" -Encoding utf8NoBOM
        } elseif (Test-Path -LiteralPath "$path.json") { throw 'Für lokale Builds einen leeren Ausgabeordner wählen.' }
    }
    Copy-Item 'Client\Assets\*.txt' "$out\Client"
    Copy-Item 'Server\Dienst.ps1' "$out\Server"
    Write-Host "LANlib $version · $out"
} finally {
    if ($Sign -and $signer) { $signer.Dispose(); $key.Dispose() }
    Pop-Location
}

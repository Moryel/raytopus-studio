# Çıktı: kurulum\RaytopusStudio-<sürüm>-setup.exe, sürüm RaytopusStudio.csproj'dan
# Gerekenler: .NET SDK, Inno Setup 6, imza için signtool
param([string]$Sertifika, [string]$ZamanDamgasi = 'http://timestamp.digicert.com')

$ErrorActionPreference = 'Stop'
$proje = Split-Path $PSScriptRoot
$ara = Join-Path $env:TEMP 'raytopus-paket'
$uygulama = "$ara\uygulama"
$net = "$ara\net"

function Test-Son([string]$ne) { if ($LASTEXITCODE -ne 0) { throw "$ne başarısız (kod $LASTEXITCODE)" } }

$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe" |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 bulunamadı' }

if (Test-Path $ara) { Remove-Item $ara -Recurse -Force }
New-Item -ItemType Directory $uygulama, "$net\host\fxr" -Force | Out-Null

'Program derleniyor'
# .NET yalnızca programın yanındaki net klasöründe aranır
dotnet publish "$proje\RaytopusStudio" -c Release -r win-x64 --no-self-contained --artifacts-path "$ara\derleme" -o $uygulama `
    -p:AppHostDotNetSearch=AppRelative -p:AppHostRelativeDotNet=net -v q -nologo
Test-Son 'Derleme'

'.NET pakete kopyalanıyor'
$kurulu = Split-Path (Get-Command dotnet).Source
function Get-Yeni([string]$klasor, [version]$enAz) {
    $s = Get-ChildItem $klasor -Directory | Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' } | ForEach-Object { [version]$_.Name } |
        Where-Object { $_.Major -eq $enAz.Major -and $_.Minor -eq $enAz.Minor -and $_ -ge $enAz } | Sort-Object | Select-Object -Last 1
    if (-not $s) { throw "$klasor içinde .NET $enAz yok" }
    "$s"
}
$gereken = (Get-Content "$uygulama\RaytopusStudio.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.frameworks
foreach ($g in $gereken) {
    $s = Get-Yeni "$kurulu\shared\$($g.name)" $g.version
    New-Item -ItemType Directory "$net\shared\$($g.name)" -Force | Out-Null
    Copy-Item "$kurulu\shared\$($g.name)\$s" "$net\shared\$($g.name)\$s" -Recurse
    "  $($g.name) $s"
}
$s = Get-Yeni "$kurulu\host\fxr" $gereken[0].version
Copy-Item "$kurulu\host\fxr\$s" "$net\host\fxr\$s" -Recurse
foreach ($d in 'LICENSE.txt', 'ThirdPartyNotices.txt') { Copy-Item "$kurulu\$d" "$uygulama\lisanslar\dotnet-$d" }

$secenek = @()
if ($Sertifika) {
    'İmzalanıyor'
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1
    if (-not $signtool) { throw 'signtool.exe bulunamadı (Windows SDK)' }
    $imza = @('sign', '/sha1', $Sertifika, '/fd', 'SHA256', '/tr', $ZamanDamgasi, '/td', 'SHA256')
    # Microsoft'un dosyaları değiştirilmeden dağıtılmalı
    & $signtool.FullName @imza "$uygulama\RaytopusStudio.exe" "$uygulama\RaytopusStudio.dll"
    Test-Son 'İmza'
    $secenek = '/DImzali', "/Simza=`$q$($signtool.FullName)`$q $($imza -join ' ') `$f"
}

'Kurulum programı hazırlanıyor'
& $iscc /Q "/DUygulama=$uygulama" "/DNet=$net" "/O$PSScriptRoot" @secenek "$PSScriptRoot\raytopus.iss"
Test-Son 'Inno Setup'
Remove-Item $ara -Recurse -Force

$cikti = Get-ChildItem "$PSScriptRoot\RaytopusStudio-*-setup.exe" | Sort-Object LastWriteTime | Select-Object -Last 1
$kim = (Get-AuthenticodeSignature $cikti.FullName).SignerCertificate.Subject
'{0} · {1:N1} MB · {2}' -f $cikti.Name, ($cikti.Length / 1MB), $(if ($kim) { "imzalayan: $kim" } else { 'dijital imza yok' })

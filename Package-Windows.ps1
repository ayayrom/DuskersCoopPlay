param(
    [string]$ClientConfig = "$PSScriptRoot/bin/Release/Windows/BepInEx/config/ayayrom.duskers.coopplay.cfg"
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content -Raw CoopPlay.csproj)).Project.PropertyGroup.Version
$root = Join-Path $PSScriptRoot ("obj/pkg-" + [guid]::NewGuid().ToString("N").Substring(0,8))
$stage = Join-Path $root 'stage'
$helper = Join-Path $stage 'CoopPlayEOS'
$runtime = Join-Path $helper 'runtime'
$dotnet = Split-Path (Get-Command dotnet.exe).Source
$framework = Get-ChildItem "$dotnet/shared/Microsoft.NETCore.App" -Directory |
    Where-Object Name -Match '^10\.0\.\d+$' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$framework -or ![Environment]::Is64BitProcess) { throw 'Use x64 PowerShell with .NET 10 x64 installed.' }

# Only include the five distributable game client fields from the private build input.
$settings = Get-Content -LiteralPath $ClientConfig
$client = @('[EOS]')
foreach ($key in 'ProductId','SandboxId','DeploymentId','ClientId','ClientSecret') {
    $line = @($settings -match "^$key\s*=\s*\S+\s*$")
    if ($line.Count -ne 1) { throw "Missing or ambiguous EOS client field $key" }
    $client += $line[0]
}
dotnet build -c Release
if ($LASTEXITCODE) { throw 'Plugin build failed' }
dotnet publish eos -c Release --no-self-contained -o $helper -p:DebugType=None
if ($LASTEXITCODE) { throw 'Helper publish failed' }
function Copy-PackageFile($source, $relative) {
    $target = Join-Path $stage $relative
    [IO.Directory]::CreateDirectory((Split-Path $target)) | Out-Null
    Copy-Item -LiteralPath $source -Destination $target
}
Copy-PackageFile 'bin/Release/net35/CoopPlay.dll' 'BepInEx/plugins/CoopPlay/CoopPlay.dll'
Copy-PackageFile '../DuskersAPI/bin/Release/net35/DuskersAPI.dll' 'BepInEx/plugins/DuskersAPI/DuskersAPI.dll'
Copy-PackageFile '../DuskersAPI/src/Preloader/bin/Release/net35/DuskersAPI.Profiles.dll' 'BepInEx/patchers/DuskersAPI/DuskersAPI.Profiles.dll'
Copy-PackageFile 'README.md' 'CoopPlay-README.md'
Copy-PackageFile 'COMMANDS.md' 'COMMANDS.md'
New-Item -ItemType Directory "$stage/BepInEx/config" | Out-Null
Set-Content -Encoding ASCII "$stage/BepInEx/config/ayayrom.duskers.coopplay.cfg" $client
foreach ($file in 'dotnet.exe','LICENSE.txt','ThirdPartyNotices.txt') {
    Copy-PackageFile "$dotnet/$file" "CoopPlayEOS/runtime/$file"
}
$fx = $framework.Name
Copy-PackageFile "$dotnet/host/fxr/$fx/hostfxr.dll" "CoopPlayEOS/runtime/host/fxr/$fx/hostfxr.dll"
New-Item -ItemType Directory "$runtime/shared/Microsoft.NETCore.App" -Force | Out-Null
Copy-Item -LiteralPath $framework.FullName -Recurse -Destination "$runtime/shared/Microsoft.NETCore.App"
foreach ($file in 'EOSSDK-Win64-Shipping.dll','xaudio2_9redist.dll','CoopPlay.EosHost.exe','CoopPlay.EosHost.dll') {
    if (!(Test-Path -LiteralPath "$helper/$file")) { throw "Missing $file" }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $root 'package.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
$verify = Join-Path $root 'test'
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $verify)
foreach ($item in Get-ChildItem -LiteralPath $stage -File -Recurse -Force) {
    $copy = $verify + $item.FullName.Substring($stage.Length)
    if ((Get-FileHash -LiteralPath $item.FullName).Hash -ne (Get-FileHash -LiteralPath $copy).Hash) {
        throw "Archive mismatch in $($item.Name)"
    }
}
$binary = [Reflection.AssemblyName]::GetAssemblyName("$verify/BepInEx/plugins/CoopPlay/CoopPlay.dll")
if ($binary.Version.ToString(3) -ne $version) { throw 'Plugin version mismatch' }
$env:COOP_TEST_HELPER = "$verify/CoopPlayEOS"
try {
    dotnet run -c Release --project tests/Integration/Runner -- --eos-check --no-steam
    if ($LASTEXITCODE) { throw 'EOS preflight failed' }
} finally { Remove-Item Env:COOP_TEST_HELPER }
$release = Join-Path $PSScriptRoot "bin/Release/CoopPlay-$version-Windows.zip"
Copy-Item -LiteralPath $zip -Destination $release
Get-FileHash -LiteralPath $release | Format-List

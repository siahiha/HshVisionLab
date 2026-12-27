#requires -Version 7.2
[CmdletBinding()]
param(
    [ValidatePattern('^\d{1,4}\.\d{1,4}\.\d{1,4}(\.\d{1,4})?$')]
    [string] $Version = '1.0.0',
    [string] $Compiler,
    [switch] $Server2012R2,
    [string] $UcrtDirectory,
    [switch] $SkipPublish,
    [switch] $StageOnly
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root '.codex-build\verify'
$publish = Join-Path $work 'publish\HshDetectionService\release_win-x64'
$ui = Join-Path $root 'DetectionManagerUi'
$stage = Join-Path $work 'setup-payload'
$service = Join-Path $stage 'Service'
$web = Join-Path $stage 'Web'
$maintenance = Join-Path $stage 'Maintenance'
$outputName = if ($Server2012R2) { 'Setup-Server2012R2' } else { 'Setup' }
[void][IO.Directory]::CreateDirectory($work)

function Get-VerifiedDependency([string] $Path, [string] $Url, [string] $Digest) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) {
        Invoke-WebRequest -Uri $Url -OutFile $Path -MaximumRetryCount 2
    }
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Digest) {
        throw "Unexpected checksum for $(Split-Path -Leaf $Path)."
    }
}

# Use a private compiler, never install software or change file associations on the build PC.
if (!$Compiler) {
    $package = Join-Path $work 'tools.innosetup.6.7.3.nupkg'
    Get-VerifiedDependency $package 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'
    $tools = Join-Path $work 'inno'
    Expand-Archive -LiteralPath $package -DestinationPath $tools -Force
    $Compiler = Join-Path $tools 'tools\ISCC.exe'
    $signature = Get-AuthenticodeSignature -LiteralPath $Compiler
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike 'CN=Pyrsys B.V.,*') {
        throw 'Compiler signature could not be verified.'
    }
}
Get-VerifiedDependency (Join-Path $work 'Farsi.isl') 'https://raw.githubusercontent.com/jrsoftware/issrc/refs/heads/main/Files/Languages/Unofficial/Farsi.isl' '9D8C569388478D71702AC9E17461F24F1842B9AC1EE6CC146BA6D14964E66520'

if (!$SkipPublish) {
    Write-Host 'Publishing the self-contained Windows service...'
    $project = Join-Path $root 'HshDetectionService\HshDetectionService.csproj'
    & dotnet publish $project -c Release -r win-x64 --self-contained true --artifacts-path $work --disable-build-servers -m:1 -p:NuGetAudit=false -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -p:IsTransformWebConfigDisabled=true -v:q 2>&1 |
        ForEach-Object { Write-Host ("$_" -replace '(?i)\w+://\S+', '[source]') }
    if ($LASTEXITCODE) { throw 'Service publish failed.' }
}

# Do not reuse a dirty stage or touch any application bin directory.
if (Test-Path -LiteralPath $stage) {
    $expected = [IO.Path]::GetFullPath((Join-Path $root '.codex-build\verify\setup-payload'))
    if ((Resolve-Path -LiteralPath $stage).Path -ne $expected -or
        !(Test-Path -LiteralPath "$stage\.generated" -PathType Leaf) -or
        (Get-Item -LiteralPath $stage).LinkType -or
        (Get-ChildItem -LiteralPath $stage -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1)) {
        throw 'Unsafe staging directory.'
    }
    Remove-Item -LiteralPath $stage -Recurse -Force
}
[void][IO.Directory]::CreateDirectory($stage)
[IO.File]::WriteAllText("$stage\.generated", 'Build-Setup')
foreach ($dir in $service,$web,$maintenance) { [void][IO.Directory]::CreateDirectory($dir) }

# Only redistributable runtime files. Never package development settings, databases or license files.
foreach ($file in Get-ChildItem -LiteralPath $publish -File -Recurse) {
    $rel = [IO.Path]::GetRelativePath($publish, $file.FullName)
    if ($rel -match '^(?:[^\\]+\.dll|HshDetectionService\.(?:exe|deps\.json|runtimeconfig\.json)|createdump\.exe|MediaMTX\\mediamtx\.exe|[a-z]{2}(?:-[a-z]+)?\\[^\\]+\.resources\.dll)$') {
        $dest = Join-Path $service $rel
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $dest))
        Copy-Item -LiteralPath $file.FullName -Destination $dest
    }
}
Copy-Item -LiteralPath "$root\third_party\mediamtx\LICENSE" -Destination "$service\MediaMTX\LICENSE.txt"
if ($Server2012R2) {
    # Older, offline systems may lack KB2999226. Use only the redistributable x64 SDK
    # files, and let Setup select them only if Windows does not supply the UCRT.
    if (!$UcrtDirectory) {
        $sdkRoot = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\Redist'
        $sdk = Get-ChildItem -LiteralPath $sdkRoot -Directory |
            Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' -and (Test-Path -LiteralPath "$($_.FullName)\ucrt\DLLs\x64\ucrtbase.dll") } |
            Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
        if (!$sdk) { throw 'Provide -UcrtDirectory pointing to the x64 Windows SDK Redist UCRT folder.' }
        $UcrtDirectory = Join-Path $sdk.FullName 'ucrt\DLLs\x64'
    }
    $runtime = @(Get-ChildItem -LiteralPath $UcrtDirectory -Filter '*.dll' -File |
        Where-Object Name -Match '^(ucrtbase|api-ms-win-(core|crt)-[\w-]+)\.dll$')
    foreach ($required in 'ucrtbase.dll','api-ms-win-crt-runtime-l1-1-0.dll','api-ms-win-crt-stdio-l1-1-0.dll','api-ms-win-crt-heap-l1-1-0.dll') {
        if ($required -notin $runtime.Name) { throw "Incomplete UCRT package: $required" }
    }
    foreach ($dll in $runtime) {
        $signature = Get-AuthenticodeSignature -LiteralPath $dll.FullName
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation,') {
            throw "Unexpected Windows SDK signature: $($dll.Name)"
        }
        $reader = [IO.BinaryReader]::new($dll.OpenRead())
        try {
            $reader.BaseStream.Position = 0x3c
            $reader.BaseStream.Position = $reader.ReadInt32()
            if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'Expected x64 runtime.' }
        } finally { $reader.Dispose() }
        Copy-Item -LiteralPath $dll.FullName -Destination $service
    }
    Write-Host "Verified $($runtime.Count) x64 runtime files for older Windows installations."
}
$catalogs = @{
    Plate = 'HshDetectionEngin.Plate\Models'
    Palm = 'HshDetectionEngin.Palm\Models'
    Face = 'HshDetectionEngin.Face\Models'
    VehicleDetection = 'HshDetectionEngin\Models\VehicleDetection'
    VehicleColor = 'HshDetectionEngin\Models\VehicleColor'
}
foreach ($name in $catalogs.Keys) {
    $folder = Join-Path $root $catalogs[$name]
    $dest = Join-Path $service "Models\$name"
    [void][IO.Directory]::CreateDirectory($dest)
    foreach ($file in Get-ChildItem -LiteralPath $folder -File) {
        if ($file.Name -notmatch '\.(hshmodel|ocr\.json|labels\.json|color\.json)$|^(?:.*\.)?(LICENSE|NOTICE)\.txt$') { continue }
        if ($file.Extension -eq '.hshmodel') {
            $reader = [IO.BinaryReader]::new($file.OpenRead())
            try { $header = [Text.Encoding]::ASCII.GetString($reader.ReadBytes(8)) } finally { $reader.Dispose() }
            if ($header -ne 'HSHM0001' -or $file.Length -le 24) { throw "Invalid package in $name." }
        }
        Copy-Item -LiteralPath $file.FullName -Destination $dest
    }
    if (!(Get-ChildItem -LiteralPath $dest -Filter '*.hshmodel')) { throw "Empty package group: $name" }
}
foreach ($required in 'HshDetectionService.exe','HshDetectionService.dll','HshDetectionService.runtimeconfig.json',
    'hostfxr.dll','coreclr.dll','e_sqlite3.dll','cvextern.dll','onnxruntime.dll','MediaMTX\mediamtx.exe',
    'vcruntime140.dll','vcruntime140_1.dll','msvcp140.dll','msvcp140_1.dll','concrt140.dll','libusb-1.0.dll',
    'Models\Plate\best.hshmodel','Models\Plate\best_416_int8_qdq_experimental.hshmodel','Models\VehicleDetection\yolox_nano.hshmodel') {
    if (!(Test-Path -LiteralPath "$service\$required" -PathType Leaf)) { throw "Missing $required." }
}
if (!(Get-ChildItem -LiteralPath $service -Filter 'opencv_videoio_ffmpeg*_64.dll')) { throw 'Missing video support.' }

Write-Host 'Building the web client...'
Push-Location -LiteralPath $ui
try {
    if (!(Test-Path -LiteralPath 'node_modules\vite\bin\vite.js')) {
        & npm.cmd ci --no-fund --no-audit --loglevel=silent
        if ($LASTEXITCODE) { throw 'Web dependency installation failed.' }
    }
    & node node_modules/typescript/bin/tsc -b
    if ($LASTEXITCODE) { throw 'Type checking failed.' }
    # Exclude developer .env files and shell variables even on older PowerShell versions.
    $buildWeb = @'
import { build } from 'vite';
for (const name of Object.keys(process.env)) if (name.startsWith('VITE_')) delete process.env[name];
await build({ envDir: process.argv[1], publicDir: false, build: {outDir: process.argv[1]}, logLevel: 'error' });
'@
    & node --input-type=module --eval $buildWeb $web
    if ($LASTEXITCODE) { throw 'Web build failed.' }
} finally { Pop-Location }
if (!(Test-Path "$web\index.html") -or !(Get-ChildItem "$web\assets" -Filter '*.js')) { throw 'Missing web files.' }
foreach ($file in Get-ChildItem -LiteralPath $web -File -Recurse) {
    if ([IO.Path]::GetRelativePath($web, $file.FullName) -notmatch '^(index\.html|assets\\[\w.-]+\.(js|css|svg|woff2?|ttf|webp|png|ico))$') {
        throw 'Unexpected web content.'
    }
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 "/out:$maintenance\Maintenance.exe" /r:System.ServiceProcess.dll /r:System.Web.Extensions.dll "$PSScriptRoot\Maintenance.cs"
if ($LASTEXITCODE) { throw 'Maintenance helper compilation failed.' }

$files = @(Get-ChildItem -LiteralPath $service,$web,$maintenance -Recurse -File)
$names = $files | ForEach-Object { [IO.Path]::GetRelativePath($stage, $_.FullName) } | Sort-Object
if ($names -match '(?i)(^|\\)(HshVisionLab|AndroidUi|.*LicenseIssuer|.*LicenseRequest)|\.(db|hshlic|pem|pfx|key|crt|apk|onnx|pdb)$') { throw 'Unexpected payload.' }
[IO.File]::WriteAllLines("$maintenance\files.txt", [string[]]$names)
Write-Host ("Payload verified. {0} files, {1} protected models." -f $files.Count,@($files | Where-Object Extension -eq '.hshmodel').Count)
if ($StageOnly) { return }
$defines = @()
if ($Server2012R2) { $defines += '/DServer2012R2' }
& $Compiler /Q @defines "/DAppVersion=$Version" "/DWork=$work" "/O$work" "/F$outputName" "$PSScriptRoot\Setup.iss"
if ($LASTEXITCODE) { throw 'Installer compilation failed.' }
$hash = (Get-FileHash -LiteralPath "$work\$outputName.exe" -Algorithm SHA256).Hash
[IO.File]::Move("$work\$outputName.exe", "$PSScriptRoot\$outputName.exe", $true)
[IO.File]::WriteAllText("$PSScriptRoot\$outputName.exe.sha256", "$hash  $outputName.exe" + [Environment]::NewLine)
Write-Host "Created $PSScriptRoot\$outputName.exe"

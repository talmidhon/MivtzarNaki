# Builds a self-extracting EXE from a packaged delivery folder. It only extracts; nothing is installed.
param([Parameter(Mandatory=$true)][string]$Folder, [string]$Output = 'artifacts/MivtzarNaki-Portable.exe')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$app = Join-Path ([IO.Path]::GetFullPath((Join-Path $repo $Folder))) 'App'
$target = [IO.Path]::GetFullPath((Join-Path $repo $Output))
$sevenZip = Join-Path $env:ProgramFiles '7-Zip'
if (-not (Test-Path -LiteralPath (Join-Path $sevenZip '7z.sfx'))) { throw '7-Zip is required.' }
if (-not (Test-Path -LiteralPath (Join-Path $app 'portable.manifest.json'))) { throw 'Not a packaged delivery folder.' }
if (Test-Path -LiteralPath $target) { throw "Output already exists: $target" }
# Extract into its own MivtzarNaki folder, so a USB root stays tidy.
$stage = Join-Path ([IO.Path]::GetTempPath()) ('mivtzar-sfx-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $stage 'MivtzarNaki') -Force | Out-Null
try {
    Copy-Item -LiteralPath $app -Destination (Join-Path $stage 'MivtzarNaki') -Recurse
    Copy-Item -LiteralPath (Join-Path (Split-Path $app -Parent) 'מבצר נקי.exe') -Destination (Join-Path $stage 'MivtzarNaki')
    # Brand the extractor: take the icon and version details of the launcher.
    $stub = Join-Path $stage 'brand.sfx'
    Copy-Item -LiteralPath (Join-Path $sevenZip '7z.sfx') -Destination $stub
    & (Join-Path $PSScriptRoot 'CopyResources.ps1') -From (Join-Path $stage 'MivtzarNaki\מבצר נקי.exe') -To $stub
    Push-Location $stage
    try { & (Join-Path $sevenZip '7z.exe') a -t7z -mx=7 "-sfx$stub" (Join-Path $stage 'payload.exe') MivtzarNaki | Out-Null }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw 'Self-extractor build failed.' }
    # Wrap it, so that a double click extracts next to the file without asking where.
    $version = (Get-Content -LiteralPath (Join-Path $app 'portable.manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json).Version
    if (([version]$version).Revision -lt 0) { $version += '.0' }
    $info = Join-Path $stage 'version.cs'
    Set-Content -LiteralPath $info -Value "[assembly: System.Reflection.AssemblyVersion(`"$version`")]`n[assembly: System.Reflection.AssemblyFileVersion(`"$version`")]"
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $csc /nologo /target:winexe /codepage:65001 /optimize "/win32icon:$(Join-Path $repo 'assets/icon/mivtzar-naki-1-shield-check.ico')" "/out:$target" "/resource:$(Join-Path $stage 'payload.exe'),payload" /reference:System.Windows.Forms.dll (Join-Path $PSScriptRoot 'Launcher/Extractor.cs') $info
    if ($LASTEXITCODE -ne 0) { throw 'Extractor build failed.' }
} finally { Remove-Item -LiteralPath $stage -Recurse -Force }
Write-Output "Created $target"

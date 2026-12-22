# -Version and -Configuration are for update tests; a release is built without them.
param([string]$Output = 'artifacts/MivtzarNaki-delivery', [string]$Version, [ValidateSet('Release','Debug')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$delivery = [IO.Path]::GetFullPath((Join-Path $repo $Output))
$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts')) + [IO.Path]::DirectorySeparatorChar
if (-not $delivery.StartsWith($artifactsRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Output must be inside repository artifacts.' }
if (Test-Path -LiteralPath $delivery) { throw "Output already exists; choose a fresh Output: $delivery" }
$app = Join-Path $delivery 'App'
$extra = @(); if ($Version) { $extra += "-p:Version=$Version" }
& dotnet publish (Join-Path $repo 'src/MivtzarNaki.App/MivtzarNaki.App.csproj') -c $Configuration -o $app --nologo @extra
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
# Windows App SDK ships a folder per language; the interface is Hebrew.
Get-ChildItem -LiteralPath $app -Directory | Where-Object { $_.Name -notin 'en-us','he-IL' -and -not (Get-ChildItem -LiteralPath $_.FullName -Recurse -File | Where-Object Extension -ne '.mui') } | Remove-Item -Recurse -Force
# The one file the user clicks, beside App. Built with the .NET Framework that is part of Windows.
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$launcher = Join-Path $delivery 'מבצר נקי.exe'
$info = Join-Path ([IO.Path]::GetTempPath()) ('mivtzar-version-' + [Guid]::NewGuid().ToString('N') + '.cs')
$numbers = (Get-Item -LiteralPath (Join-Path $app 'MivtzarNaki.exe')).VersionInfo.FileVersion
Set-Content -LiteralPath $info -Value "[assembly: System.Reflection.AssemblyVersion(`"$numbers`")][assembly: System.Reflection.AssemblyFileVersion(`"$numbers`")]"
& $csc /nologo /target:winexe /codepage:65001 /optimize "/win32icon:$(Join-Path $repo 'assets/icon/mivtzar-naki-1-shield-check.ico')" "/out:$launcher" /reference:System.Windows.Forms.dll (Join-Path $repo 'tools/Launcher/Launcher.cs') $info
if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed.' }
Remove-Item -LiteralPath $info
# Keep SDK-generated metadata and all native/runtime dependencies; remove development symbols only.
Get-ChildItem -LiteralPath $app -Recurse -File -Filter '*.pdb' | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
$files = [ordered]@{}
Get-ChildItem -LiteralPath $app -Recurse -File | Sort-Object FullName | ForEach-Object {
    $name = $_.FullName.Substring($app.Length + 1).Replace('\','/')
    $files[$name] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
}
$built = (Get-Item -LiteralPath (Join-Path $app 'MivtzarNaki.exe')).VersionInfo.ProductVersion.Split('+')[0]
if ($built -notmatch '^\d+\.\d+\.\d+(\.[1-9]\d*)?$') { throw 'Invalid application version.' }
$manifest = [ordered]@{ Version = $built; Files = $files }
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 -LiteralPath (Join-Path $app 'portable.manifest.json')
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$zip = Join-Path (Split-Path $delivery -Parent) ((Split-Path $delivery -Leaf) + '-win-x64.zip')
if (Test-Path -LiteralPath $zip) { throw 'ZIP already exists.' }
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    Get-ChildItem -LiteralPath $app -Recurse -File | ForEach-Object {
        $entry = $_.FullName.Substring($delivery.Length + 1).Replace('\','/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally { $archive.Dispose() }
[pscustomobject]@{ Folder=$delivery; Zip=$zip; FolderBytes=(Get-ChildItem -LiteralPath $app -Recurse -File | Measure-Object Length -Sum).Sum; ZipBytes=(Get-Item -LiteralPath $zip).Length; ZipSha256=(Get-FileHash -LiteralPath $zip).Hash; Files=$files.Count+1 } | ConvertTo-Json | Tee-Object -FilePath (Join-Path (Split-Path $delivery -Parent) ((Split-Path $delivery -Leaf) + '-measurements.json'))

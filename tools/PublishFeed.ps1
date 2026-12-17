param([Parameter(Mandatory=$true)][string]$Tag,[string]$Repository='talmidhon/MivtzarNaki')
$ErrorActionPreference='Stop'
if($Repository -ne 'talmidhon/MivtzarNaki' -or $Tag -notmatch '^v\d+\.\d+\.\d+$') { throw 'Unexpected repository/tag' }
$release=gh api "repos/$Repository/releases/tags/$Tag" | ConvertFrom-Json
if($LASTEXITCODE -ne 0 -or $release.draft -or $release.prerelease) { throw 'Only published stable releases may update the feed' }
$latest=gh api "repos/$Repository/releases/latest" | ConvertFrom-Json
if($LASTEXITCODE -ne 0 -or $latest.tag_name -ne $Tag) { throw 'Feed must point to latest stable release' }
$asset=@($release.assets | Where-Object name -EQ 'MivtzarNaki.exe')
if($asset.Count -ne 1) { throw 'Missing release EXE' }
$temp=Join-Path ([IO.Path]::GetTempPath()) ('mivtzar-feed-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
try {
 gh release download $Tag --repo $Repository --dir $temp --pattern 'MivtzarNaki.exe'
 if($LASTEXITCODE -ne 0) { throw 'Release asset download failed' }
 $exe=Join-Path $temp 'MivtzarNaki.exe'
 $hash=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
 # GitHub records the digest of each uploaded asset.
 if($asset[0].digest -and $asset[0].digest -ne "sha256:$hash") { throw 'Checksum mismatch' }
 $run=Start-Process -FilePath $exe -ArgumentList "-o$temp/x",'-y' -PassThru -Wait
 if($run.ExitCode -ne 0) { throw 'Extraction failed' }
 $manifestPath=Join-Path $temp 'x/MivtzarNaki/App/portable.manifest.json'
 if(-not (Test-Path -LiteralPath $manifestPath)) { throw 'Missing folder manifest' }
 $manifest=Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
 if($manifest.Version -ne $Tag.Substring(1)) { throw 'Release/manifest version mismatch' }
 $oldPath=Join-Path (Split-Path $PSScriptRoot -Parent) 'version.json'
 if(Test-Path -LiteralPath $oldPath) {
  $old=Get-Content -LiteralPath $oldPath -Raw -Encoding UTF8 | ConvertFrom-Json
  if([version]$old.latest_version -gt [version]$manifest.Version) { throw 'Metadata downgrade rejected' }
 }
 # What is new comes from the release body (the section after the "what's new" heading), read as raw UTF-8 bytes:
 # a pipe would decode Hebrew with the console code page. The heading is matched by escapes, so this file stays ASCII.
 $bodyFile=Join-Path $temp 'body.md'
 Start-Process -FilePath gh -ArgumentList 'release','view',$Tag,'--repo',$Repository,'--json','body','--jq','.body' -RedirectStandardOutput $bodyFile -Wait -NoNewWindow
 $body=if(Test-Path -LiteralPath $bodyFile) { [IO.File]::ReadAllText($bodyFile,(New-Object Text.UTF8Encoding($false))) } else { '' }
 $found=[regex]::Match($body,'(?ms)^##\s*מה\s+חדש[ \t]*\r?\n(.*?)(?=^##\s|^</div>|\z)')
 $notes=''
 if($found.Success) { $notes=(($found.Groups[1].Value -split '\r?\n' | ForEach-Object { ($_.Trim() -replace '^[-*]\s*','') } | Where-Object { $_ }) -join "`n") }
 if(-not $notes) { Write-Warning "Release $Tag has no what's-new section" }
 # Earlier releases stay, so someone who skipped versions sees all of them; the newest 20 are kept.
 $history=@()
 if($old -and $old.history) { $history=@($old.history | Where-Object { $_.version -ne $manifest.Version }) }
 if($notes) { $history=@([pscustomobject]@{version=$manifest.Version;text=$notes}) + $history }
 $history=@($history | Select-Object -First 20)
 $feed=[ordered]@{latest_version=$manifest.Version;download_url=$asset[0].browser_download_url;sha256=$hash;message='';title='';whats_new=$notes;button_text='';button_url='';is_critical=$false;rules=@();history=$history}
 # HTTP JSON must not carry a UTF-8 BOM: the baseline byte parser rejects it.
 [IO.File]::WriteAllText($oldPath, ($feed | ConvertTo-Json -Depth 5) + "`n", (New-Object Text.UTF8Encoding($false)))
 Write-Output "Verified published release $Tag, SHA256=$hash"
} finally {
 # Known, freshly created temporary directory; no repository or user data is removed.
 if([IO.Path]::GetFullPath($temp).StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $temp -Recurse -Force }
}

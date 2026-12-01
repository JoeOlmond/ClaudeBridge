# Builds a clean copy of the mod for a Steam Workshop upload.
#
# RimWorld's uploader sends the whole mod folder, and this dev folder also holds .git, the source,
# backups and private notes. This script copies only the files that ship into Mods\PersonaCore_Upload,
# and sets the dev folder's About.xml aside so RimWorld sees just one copy of the mod.
#
# Then: start RimWorld, Mods > Persona Core > Upload to Steam Workshop, close RimWorld,
# and run finish-upload.ps1.

$ErrorActionPreference = 'Stop'
$dev    = Split-Path -Parent $PSScriptRoot
$mods   = Split-Path -Parent $dev
$upload = Join-Path $mods 'PersonaCore_Upload'

if (Get-Process RimWorld* -ErrorAction SilentlyContinue) { throw 'Close RimWorld first.' }
if (-not (Test-Path (Join-Path $dev 'About\PublishedFileId.txt'))) {
    throw 'About\PublishedFileId.txt is missing; the upload would create a new Workshop item instead of updating the existing one.'
}
if (Test-Path $upload) { Remove-Item $upload -Recurse -Force }
New-Item -ItemType Directory $upload | Out-Null

# Everything that ships. Anything not listed here stays out.
$ship = @('1.6', 'About', 'docs', 'Guides', 'LICENSE', 'README.md', 'BLUEPRINTER.md', 'COMBAT_AI.md')
foreach ($item in $ship) {
    Copy-Item (Join-Path $dev $item) -Destination $upload -Recurse
}

# Hide the dev copy from RimWorld (same packageId) until finish-upload.ps1 puts it back.
Rename-Item (Join-Path $dev 'About\About.xml') 'About.xml.uploading'

$size = (Get-ChildItem $upload -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Upload folder ready: {0} ({1:N2} MB)" -f $upload, ($size / 1MB))
Get-ChildItem $upload | Select-Object -ExpandProperty Name
Write-Host "`nNow upload from RimWorld (Development mode on, Mods > Persona Core > Upload to Steam Workshop), close it, then run finish-upload.ps1."

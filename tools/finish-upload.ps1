# Undoes prepare-upload.ps1: removes the clean upload copy and makes the dev folder a mod again.

$ErrorActionPreference = 'Stop'
$dev    = Split-Path -Parent $PSScriptRoot
$mods   = Split-Path -Parent $dev
$upload = Join-Path $mods 'PersonaCore_Upload'

if (Get-Process RimWorld* -ErrorAction SilentlyContinue) { throw 'Close RimWorld first.' }

# Keep the Workshop item ID if the upload wrote or changed it.
$uploadedId = Join-Path $upload 'About\PublishedFileId.txt'
if (Test-Path $uploadedId) { Copy-Item $uploadedId (Join-Path $dev 'About\PublishedFileId.txt') -Force }

$aside = Join-Path $dev 'About\About.xml.uploading'
if (Test-Path $aside) { Rename-Item $aside 'About.xml' }
if (Test-Path $upload) { Remove-Item $upload -Recurse -Force }

Write-Host 'Done: the dev folder is the active mod again and the upload copy is removed.'

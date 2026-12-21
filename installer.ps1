# ZX Downloader - Script d'installation
# Ce script copie les fichiers de l'application dans Program Files et crée un raccourci Bureau.

$ErrorActionPreference = "Stop"

# Garde-fous (audit phase 4) : la copie vers Program Files exige les droits
# administrateur, et copier par-dessus une application en cours d'exécution
# heurte des fichiers verrouillés et laisse une installation partielle.
$principal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "Cette installation requiert les droits administrateur (ecriture dans Program Files)." -ForegroundColor Red
    Write-Host "Relancez le script en administrateur, par exemple :" -ForegroundColor Yellow
    Write-Host "  Start-Process powershell -Verb RunAs -ArgumentList '-ExecutionPolicy','Bypass','-File','$PSScriptRoot\installer.ps1'" -ForegroundColor Yellow
    exit 1
}
if (Get-Process ZxDownloader.App -ErrorAction SilentlyContinue) {
    Write-Host "ZX Downloader est en cours d'execution : fermez l'application avant d'installer ou de mettre a jour (fichiers verrouilles)." -ForegroundColor Red
    exit 1
}

$source = "$PSScriptRoot\ZxDownloader"
$dest = "$env:ProgramFiles\ZX Downloader"

Write-Host "Installation de ZX Downloader..." -ForegroundColor Cyan

# Création du dossier d'installation
if (-not (Test-Path $dest)) {
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
}

# Copie des fichiers
Copy-Item -Path "$source\*" -Destination $dest -Recurse -Force

# Création du raccourci Bureau
$WshShell = New-Object -ComObject WScript.Shell
$shortcut = $WshShell.CreateShortcut("$env:USERPROFILE\Desktop\ZX Downloader.lnk")
$shortcut.TargetPath = "$dest\ZxDownloader.App.exe"
$shortcut.WorkingDirectory = $dest
$shortcut.Description = "ZX Downloader - Téléchargeur multimédia"
$shortcut.Save()

Write-Host "Installation terminée !" -ForegroundColor Green
Write-Host "Le raccourci 'ZX Downloader' a été créé sur le Bureau." -ForegroundColor Green
Write-Host "Vous pouvez aussi lancer : $dest\ZxDownloader.App.exe" -ForegroundColor Green

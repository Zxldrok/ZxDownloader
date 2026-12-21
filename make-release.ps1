# ZX Downloader — Script de construction de la version Release
#
# Gate : tests unitaires d'abord (intégrations exclues — réseau requis), puis
# publie l'application en auto-contenu (win-x64), complète le dossier publish
# (le publish WinUI 3 omet parfois App.xbf / MainWindow.xbf / ZxDownloader.App.pri,
# ce qui provoque un crash « XAML parsing failed » au démarrage), vérifie le
# lancement puis archive le tout dans un ZIP.

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$proj = Join-Path $root "src\ZxDownloader.App\ZxDownloader.App.csproj"
$bin  = Join-Path $root "src\ZxDownloader.App\bin\Release\net9.0-windows10.0.19041.0\win-x64"
$out  = Join-Path $root "release\ZxDownloader"

# Nettoyage préalable : une instance en cours verrouille les DLL du dossier de
# sortie et un publish partiel laisserait un dossier mélangé (ancien .pri +
# nouveau exe) — cause des crashs « Cannot find a Resource » au lancement des
# pages. On tue l'app et on repart d'un dossier vide.
Get-Process ZxDownloader.App -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# Gate qualité : les tests unitaires doivent passer avant de publier (les tests
# d'intégration, qui requièrent le réseau, sont exclus par le filtre).
Write-Host "1/5  Tests unitaires (gate)…" -ForegroundColor Cyan
$testProj = Join-Path $root "tests\ZxDownloader.Tests\ZxDownloader.Tests.csproj"
dotnet test $testProj -c Release --filter "Category!=Integration" --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Tests unitaires en échec — publication interrompue."
}

Write-Host "2/5  Publication Release…" -ForegroundColor Cyan
dotnet publish $proj -c Release -o $out
# dotnet publish échoue avec un code de sortie natif : $ErrorActionPreference
# ne le voit pas. Sans ce test, un ZIP périmé (binaires anciens) serait publié.
if ($LASTEXITCODE -ne 0) {
    throw "La publication a échoué (code $LASTEXITCODE) — ZIP non généré."
}

Write-Host "3/5  Compléter les fichiers XAML omis par le publish…" -ForegroundColor Cyan
foreach ($file in @("App.xbf", "MainWindow.xbf", "ZxDownloader.App.pri")) {
    $srcFile = Join-Path $bin $file
    if (Test-Path $srcFile) {
        # Toujours recopier : le publish omet ces fichiers, et une copie
        # précédente dans $out serait périmée (correctifs XAML non pris en compte).
        Copy-Item $srcFile -Destination $out -Force
        Write-Host "     Copié : $file"
    }
}

Write-Host "4/5  Vérification du lancement…" -ForegroundColor Cyan
$exe = Join-Path $out "ZxDownloader.App.exe"
$proc = Start-Process $exe -PassThru
Start-Sleep -Seconds 8
if (Get-Process -Id $proc.Id -ErrorAction SilentlyContinue) {
    Write-Host "     L'application démarre et reste ouverte." -ForegroundColor Green
    Stop-Process -Id $proc.Id -ErrorAction SilentlyContinue
} else {
    throw "L'application ne démarre pas — ZIP non généré."
}

Write-Host "5/5  Archivage…" -ForegroundColor Cyan
$zip = Join-Path $root "release\ZxDownloader-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
# Source suivie par git à la racine (release/ est ignoré : y stocker la source
# du installer la ferait disparaître de la repo et du ZIP lors d'un clean).
$installer = Join-Path $root "installer.ps1"
$paths = if (Test-Path $installer) { @($out, $installer) } else { @($out) }
Compress-Archive -Path $paths -DestinationPath $zip -CompressionLevel Optimal
$size = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "     ZIP : $zip ($size Mo)" -ForegroundColor Green
Write-Host "Terminé." -ForegroundColor Green
# ZX Downloader

**Téléchargeur multimédia natif pour Windows 11** — Interface moderne inspirée de Stacher7, propulsée par yt-dlp et FFmpeg.

---

## Fonctionnalités

- **Téléchargement vidéo** : MP4, MKV, WebM, MOV — résolutions 144p à 4320p (8K)
- **Extraction audio** : MP3, M4A, FLAC, WAV, Opus — bitrates 128/192/256/320 kbps
- **Playlists et URLs multiples** : import en lot avec sélection par case à cocher
- **Conversion** : copie de flux preferée, ré-encoding uniquement si nécessaire
- **File d'attente** : téléchargements concurrents (paramétrable), pause/reprise/annulation
- **Historique persistant** : SQLite, survit aux redémarrages, recherche/filtrage
- **Thème sombre Fluent** : interface premium minimaliste (charcoal/graphite)
- **100 % local** : aucune API payante, aucun cloud, aucun compte requis

---

## Prérequis

- **Windows 11** (ou Windows 10 version 19041+)
- **yt-dlp** : `C:\Users\<USER>\AppData\Local\Programs\Python\Python311\Scripts\yt-dlp.exe`
  - ou dans le PATH : `winget install yt-dlp` / `pip install yt-dlp`
- **FFmpeg** : `C:\ProgramData\chocolatey\bin\ffmpeg.exe` + `ffprobe.exe`
  - ou dans le PATH : `winget install ffmpeg` / `choco install ffmpeg`

L'application détecte automatiquement ces composants au démarrage.

---

## Installation

### Méthode 1 : Script PowerShell (recommandé)

1. Décompressez `ZxDownloader-win-x64.zip` dans un dossier temporaire
2. Ouvrez PowerShell **en tant qu'administrateur**
3. Exécutez :
   ```powershell
   .\installer.ps1
   ```
4. Un raccourci **ZX Downloader** apparaît sur le Bureau

### Méthode 2 : Installation manuelle

1. Décompressez `ZxDownloader-win-x64.zip`
2. Copiez le dossier `ZxDownloader` dans `C:\Program Files\ZX Downloader`
3. Lancez `C:\Program Files\ZX Downloader\ZxDownloader.App.exe`

### Méthode 3 : Exécution directe (sans installation)

```powershell
.\ZxDownloader\ZxDownloader.App.exe
```

---

## Mise à jour

- **Application** : fermez ZX Downloader, décompressez le nouveau ZIP, puis
  relancez `installer.ps1` en administrateur. Le script refuse de copier si
  l'application est en cours d'exécution (fichiers verrouillés).
- **yt-dlp** : dans **Paramètres → Components**, « Vérifier les mises à jour »
  compare la version locale à la dernière release GitHub, puis « Mettre à jour »
  remplace le binaire après contrôle anti-téléchargement tronqué.

---

## Utilisation

### Téléchargement vidéo

1. Collez une URL (ou plusieurs, une par ligne) dans le champ **URL**
2. L'application analyse le média et affiche les métadonnées (titre, durée, formats disponibles)
3. Sélectionnez le format (vidéo seule, vidéo+audio, audio seule, résolution spécifique)
4. Cliquez sur **Télécharger** — progression en temps réel

### Extraction audio

1. Collez l'URL vidéo
2. Dans **Format**, sélectionnez un format audio (MP3, M4A, FLAC, WAV, Opus)
3. Choisissez le bitrate (128/192/256/320 kbps) ou « Lossless » pour FLAC
4. Le téléchargement extrait automatiquement la piste audio

### Playlists

1. Collez l'URL d'une playlist YouTube
2. L'application liste toutes les vidéos avec des cases à cocher
3. Sélectionnez les vidéos à télécharger
4. Cliquez sur **Télécharger la sélection**

### File d'attente et historique

- **Queue** : tâches en cours, pause/reprise/annulation
- **History** : toutes les tâches terminées, recherche par titre/URL, re-téléchargement possible

---

## Paramètres

Accessible via **Settings** dans la barre latérale :

- **General** : langue, notifications, surveillance du presse-papiers
- **Downloads** : dossier de destination, concurrence maximale, qualité/préférence par défaut, limite de débit
- **Components** : chemins personnalisés pour yt-dlp et FFmpeg (si détectés automatiquement)

Tous les paramètres sont persistés dans `%LOCALAPPDATA%\ZXDownloader\settings.db`.

---

## Architecture technique

- **Framework** : .NET 9, WinUI 3, Windows App SDK 2.7.0
- **Pattern** : MVVM (CommunityToolkit.Mvvm), racine de composition manuelle (`AppServices` — pas de conteneur DI)
- **Moteurs** :
  - **yt-dlp** : téléchargement, analyse, playlists
  - **FFmpeg/ffprobe** : conversion, extraction audio, sondage média
- **Persistance** : SQLite (history.db, settings.db)
- **Tests** : 70 tests (66 unitaires + 4 intégration avec réseau réel)

Voir `docs/TECHNIQUE.md` pour les détails d'implémentation.

---

## Licence

MIT — libre d'utilisation, de modification et de distribution.

---

## Crédits

- [yt-dlp](https://github.com/yt-dlp/yt-dlp) — moteur de téléchargement
- [FFmpeg](https://ffmpeg.org) — traitement média
- [Stacher7](https://github.com/Stacher7/Stacher) — inspiration UI/UX
- [Windows App SDK](https://learn.microsoft.com/windows/apps/windows-app-sdk) — framework WinUI 3
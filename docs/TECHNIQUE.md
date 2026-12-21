# Documentation technique — ZX Downloader

## Architecture

### Projects

| Projet | Rôle | Dépendances |
|--------|------|-------------|
| **ZxDownloader.Core** | Contrats, modèles, services (DownloadManager, ProcessRunner, UrlValidator, ComponentLocator) | — |
| **ZxDownloader.DownloadEngine** | Moteur yt-dlp : analyse, téléchargement, playlists, formats | Core |
| **ZxDownloader.MediaEngine** | Moteur FFmpeg : conversion, extraction audio, sondage | Core |
| **ZxDownloader.Persistence** | SQLite : repository (historique), settings store | Core |
| **ZxDownloader.App** | Interface WinUI 3 : pages, ViewModels, services UI | Core, DownloadEngine, MediaEngine, Persistence |
| **ZxDownloader.Tests** | 70 tests (xUnit) : unitaires + intégration | Tous |

### Patterns

- **MVVM** : CommunityToolkit.Mvvm (ObservableObject, RelayCommand, source generators)
- **Composition root** : `AppServices` — injection manuelle par constructeur (pas de conteneur DI : un seul point d'assemblage, services créés une fois, consommés par interfaces)
- **Async/await** : tous les I/O réseau/disque sont non-bloquants
- **Events** : DownloadManager émet TaskUpdated et ProgressReceived pour la UI
- **Thème** : sombre uniquement par conception (`Themes/DarkResources.xaml` ; aucun dictionnaire clair livré). Contraste texte/accent conforme WCAG AA : `OnAccentBrush` (noir profond) sur l'émeraude ≈ 7:1, contre 2,7:1 pour du blanc. Focus visuel émeraude (WCAG 2.4.7)

---

## Moteurs

### yt-dlp (ZxDownloader.DownloadEngine)

**Analyse** (`AnalyzeAsync`) :
- Commande : `yt-dlp -J --no-download <url>`
- Parse le JSON complet : id, title, duration, formats, thumbnails
- Mapping vers `MediaInfo` et `AvailableFormat` (HasVideo/HasAudio dérivés de width/height/codec)

**Téléchargement** (`DownloadAsync`) :
- Sélecteur de format selon `SelectedFormatLabel` :
  - « Meilleure qualité » → `bestvideo*+bestaudio/best`
  - « Vidéo seule » → `bestvideo/best`
  - « Audio seule » → `bestaudio/best`
  - Résolution spécifique → `bestvideo[height<={h}]+bestaudio/best[height<={h}]`
- Progression : parse stdout lignes `[download] XX.X% of ...` → émet `ProgressUpdate`
- Fusion vidéo+audio : yt-dlp appelle FFmpeg automatiquement si nécessaire

**Playlists** :
- yt-dlp gère nativement les playlists : `--yes` + `--download-archive` optionnel
- L'app parse le JSON playlist et expose chaque item avec un checkbox

### FFmpeg (ZxDownloader.MediaEngine)

**Conversion** (`ConvertAsync`) :
- Si `streamCopyWhenPossible=true` et même conteneur → `-c copy` (pas de ré-encoding)
- Sinon : ré-encoding avec bitrate optionnel (audio) ou qualité vidéo par défaut
- Sortie : fichier temporaires, puis rename avec gestion des collisions (`(1)`, `(2)`, ...)

**Sondage** (`ProbeAsync`) :
- Commande : `ffprobe -v error -show_entries stream=codec_type,codec_name -of csv=p=0 <file>`
- Parse le CSV (attention : ordre des champs peut varier — le parser gère les deux)
- Retourne `MediaProbeResult` avec VideoCodecs, AudioCodecs, Container

**Détection automatique** (`ComponentLocator`) :
- Cherche yt-dlp et FFmpeg dans : PATH, ProgramData\chocolatey\bin, AppData\Local\Programs
- Fallback : chemins configurés dans settings.db

---

## Persistance

### SQLite

**Base de données** : `%LOCALAPPDATA%\ZXDownloader\`
- `history.db` : table `Tasks` (id, url, title, status, format, output_path, timestamps, error_message)
- `settings.db` : table `Settings` (key, value) — toutes les préférences utilisateur

**Repository** (`SqliteTaskRepository`) :
- `SaveAsync(DownloadTask)` : upsert par id
- `GetAllAsync()` : recharge la file d'attente au démarrage
- `SearchAsync(query)` : filtre par titre ou URL (LIKE %query%)
- `DeleteAsync(id)` : suppression (déjà fait dans DownloadManager.Remove)

**SettingsStore** :
- `Get<T>(key, default)` / `Set<T>(key, value)` : sérialisation JSON pour les valeurs complexes
- Clés standardisées : `general.language`, `downloads.destination`, `downloads.maxconcurrent`, etc.

---

## Concurrency et threading

### DownloadManager

- **ConcurrencyGate** : sémaphore personnalisé avec queue de tickets (pas de deadlock avec `SemaphoreSlim(0)`)
- **Lock `_gate`** : sérialise les transitions d'état (Telechargement → Terminal, Annule, Echoue)
- **Cancellation** : chaque worker a son propre CTS ; les workers périmés vérifient `ReferenceEquals(state.Cts, cts)` sous lock avant d'écrire l'état
- **Race condition corrigée** : après ResumeAsync, l'ancien worker ne peut plus écrire Annule (status EnAttente exclue du guard)
- **Transfert atomique** : le check d'état et le détachement du CTS se font dans le même `lock` (aucune fenêtre entre les deux)
- **Cancel refuse une tâche déjà Termine** ; **Dispose est idempotent** (un second appel sans effet)

### ProcessRunner

- **Débit stdout/stderr** : les tâches de lecture sont démarrant **après** `process.Start()` (sinon InvalidOperationException)
- **Cancellation** : `WaitForExitAsync(ct)` dans le try/catch — le TaskCanceledException est attrapé et le process est tué proprement
- **Timeout** : CancellationTokenSource avec timeout, marque `TimedOut=true` dans ProcessResult
- **Plafond mémoire** : stdout/stderr bornés à 32 Mo par stream ; au-delà un marqueur `CappedMarker` remplace la suite (pas de saturation par un process bavard)

### UI thread

- ViewModels créés **une seule fois** dans AppServices (thread UI)
- Les pages lisent `AppServices.Current!.XxxVm` (pas de new ViewModel par page)
- Les événements DownloadManager sont marbrés vers le thread UI via `DispatcherQueue`

---

## Tests

### Suite unitaire (66 tests)

- **UrlValidatorTests** : extraction d'URLs, validation, pré-filtre Contains (pas Regex anchored)
- **DownloadManagerTests** : enqueue, pause/resume, cancel, retry, doublons rejetés, races d'état (transfert CTS atomique, guards ReferenceEquals), Dispose idempotent
- **YtDlpProgressParserTests** : parsing des lignes de progression yt-dlp
- **FormatSelectionTests** : sélecteurs de format (MeilleureQualite, VideoSeule, AudioSeule, Résolution)
- **ProcessRunnerTests** : démarrage, timeout, cancellation, orphan cleanup, plafond mémoire des streams (32 Mo, marqueur CappedMarker)
- **SqliteRepositoryTests** : save, load, search, delete
- **SettingsStoreTests** : get/set, types complexes (JSON)
- **FfmpegMediaEngineTests** : détection FFmpeg, génération WAV, conversion WAV→MP3, stream copy, probe
- **FileLoggerTests** : rotation (10 Mo × 5 générations), purge 30 jours, niveaux de log
- **YtDlpEngineTests** : sélection des fichiers aboutis (existants et non vides ; artefacts temporaires .part/.ytdl/.tmp/.temp ignorés)

### Suite intégration (4 tests)

- **YtDlp_IsDetected_WithVersion** : yt-dlp présent + version date-format
- **Analyze_ReturnsMetadata** : analyse URL réelle (samplelib.com, fichier minimal)
- **Download_ProducesFile_WithRealProgress** : téléchargement réel + événements Progress
- **InvalidUrl_FailsGracefully** : EngineException sur domaine inexistant

**Marqueurs** : `[Trait("Category", "Integration")]` — le gate de release (`make-release.ps1`) les exclut via `--filter "Category!=Integration"` ; un run manuel complet les inclus.

---

## Débogage et logs

### Logs structurés

- **ILogger** (Microsoft.Extensions.Logging) : tous les services loggent les erreurs et événements clés
- **Niveau** : Information (démarrage, tâches complétées), Warning (échecs recoverables), Error (exceptions non attrapées)
- **Destination** : fichier journalier `%LOCALAPPDATA%\ZXDownloader\logs\zx-downloader-yyyyMMdd.log` (toujours actif, sans réglage) + console en debug
- **Rotation** : 10 Mo par fichier, 5 générations conservées ; purge automatique des fichiers > 30 jours au démarrage (`FileLogger.PurgeOldLogs`)

### Messages d'erreur utilisateur

- **Français** : tous les messages UI sont en français (« Téléchargement terminé », « FFmpeg introuvable », etc.)
- **Détail technique** : les logs contiennent la stack trace et le stderr du process enfant
- **Pas de fabrication** : si la progression est inconnue → affiche « — » (jamais de faux pourcentage)

---

## Performance

- **Démarrage** : < 2 secondes (détection des composants + chargement DB)
- **Téléchargement** : limité par le réseau ; la concurrence (MaxConcurrent) évite la saturation
- **Conversion** : FFmpeg stream copy = instantané ; ré-encoding = CPU-bound (progression réelle)
- **Mémoire** : les thumbnails sont chargés à la demande (InMemoryRandomAccessStream, pas de cache illimité)

---

## Sécurité

- **Pas d'exécution arbitraire** : les commandes sont construites avec des arguments tabulés (pas de shell injection)
- **Paths validés** : DestinationFolder est vérifié (existe, writable) avant téléchargement
- **URLs validées** : seulement http/https, pas de javascript: ou file://
- **Sandbox** : l'app tourne en unpackaged (pas de AppX) mais sans accès admin requis

---

## Maintenance

### Mise à jour yt-dlp / FFmpeg

1. Télécharger la nouvelle version
2. Remplacer l'exécutable dans le PATH ou le dossier configuré
3. L'app détecte la nouvelle version au prochain démarrage

### Migration de schéma SQLite

- Les tables ont une colonne `schema_version` (actuellement 1)
- Future migrations : ajouter une colonne ou une table, incrémenter schema_version, migrer les données existantes

### Ajout d'un nouveau format

1. Ajouter l'entrée dans `FormatSelectionTests` et le sélecteur dans `YtDlpDownloadEngine.BuildFormatSelector`
2. Tester avec une URL réelle (intégrations)
3. Mettre à jour la UI (dropdown dans DownloadPage.xaml)

---

## Contacts et support

- **Issues** : GitHub (si le projet est public)
- **Logs** : fichier journalier toujours actif dans `%LOCALAPPDATA%\ZXDownloader\logs\` (rotation + purge automatique)
- **Pas de télémétrie** : aucune donnée n'est envoyée à un serveur distant
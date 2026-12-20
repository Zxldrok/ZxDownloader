using System;
using System.Net.Http;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ZxDownloader.App.Services;

/// <summary>
/// Télécharge et décode les miniatures depuis Internet.
/// Aucune donnée simulée : si le téléchargement échoue, l'image reste vide.
/// </summary>
public sealed class ThumbnailService : IDisposable
{
    // Le Historique peut contenir des centaines de tâches : sans limite,
    // chaque vue lancerait un téléchargement de miniature en parallèle et
    // saturerait le réseau/fils UI (gel perçu comme un crash).
    private static readonly SemaphoreSlim _gate = new(4);
    // Le décodage des BitmapImage a lieu sur le fil UI (affinité XAML) ; on
    // limite la concurrence pour que le fil reste fluide quand des dizaines de
    // miniatures arrivent d'un coup (Historique).
    private static readonly SemaphoreSlim _decodeGate = new(2);

    private readonly HttpClient _http;

    public ThumbnailService()
    {
        _http = new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(20);
        // Certains CDN (i.ytimg.com) refusent le User-Agent par défaut de .NET.
        _http.DefaultRequestHeaders.Add("User-Agent", "ZxDownloader/1.0");
    }

    /// <summary>Télécharge les octets de la miniature. Peut être appelé de
    /// n'importe quel thread (réseau uniquement).</summary>
    public async Task<byte[]?> DownloadAsync(string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _http.GetByteArrayAsync(url, ct);
        }
        catch (Exception ex)
        {
            // Une miniature indisponible ne doit pas bloquer le flux principal,
            // mais l'échec doit rester visible dans le journal.
            AppServices.Current?.Logger.Warn($"Miniature inaccessible : {url} :: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Décode les octets en BitmapImage. DOIT être appelé sur le fil UI :
    /// les objets XAML (BitmapImage) ont une affinité de fil — le créer ailleurs
    /// provoque une COMException silencieuse et une miniature vide.</summary>
    public static async Task<BitmapImage?> CreateBitmapAsync(byte[] bytes)
    {
        // Pas de ConfigureAwait(false) ici : la suite de la méthode doit revenir
        // sur le fil UI (affinité des objets XAML). Le ConfigureAwait(false)
        // précédent faisait décoder hors fil UI → COMException silencieuse.
        await _decodeGate.WaitAsync();
        try
        {
            // Le stream n'est pas disposed : BitmapImage peut le relire après décodage.
            var stream = new InMemoryRandomAccessStream();
            using var writer = new DataWriter(stream);
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch (Exception ex)
        {
            AppServices.Current?.Logger.Warn($"Décodage miniature impossible :: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            _decodeGate.Release();
        }
    }

    public void Dispose() => _http.Dispose();
}

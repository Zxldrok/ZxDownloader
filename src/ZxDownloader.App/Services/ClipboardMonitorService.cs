using System;
using System.Runtime.InteropServices;
using ZxDownloader.Core.Services;

namespace ZxDownloader.App.Services;

/// <summary>
/// Surveillance optionnelle du presse-papiers : détecte une URL YouTube
/// (ou toute URL http/https plausible) et la propose à l'utilisateur.
/// Désactivable dans les paramètres ; aucun polling quand désactivé.
/// </summary>
public sealed class ClipboardMonitorService : IDisposable
{
    private readonly Func<string?> _readClipboard;
    private readonly TimeSpan _interval;
    private CancellationTokenSource? _cts;
    private string? _lastSeen;
    private bool _probeLogged;

    public ClipboardMonitorService()
        : this(ReadWin32Clipboard, TimeSpan.FromSeconds(1.5))
    {
    }

    // La lecture passe par l'API Win32 du presse-papiers : l'API UWP
    // (Clipboard.GetContent) exige le fil UI et échoue silencieusement depuis
    // le fil de surveillance du moniteur, si bien qu'aucun lien n'était détecté.
    private const uint CF_UNICODETEXT = 13;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);

    private static string? ReadWin32Clipboard()
    {
        if (!OpenClipboard(IntPtr.Zero))
            return null;
        try
        {
            var hMem = GetClipboardData(CF_UNICODETEXT);
            if (hMem == IntPtr.Zero)
                return null;
            var ptr = GlobalLock(hMem);
            if (ptr == IntPtr.Zero)
                return null;
            var text = Marshal.PtrToStringUni(ptr);
            GlobalUnlock(hMem);
            return text;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public ClipboardMonitorService(Func<string?> readClipboard, TimeSpan interval)
    {
        _readClipboard = readClipboard;
        _interval = interval;
    }

    public event EventHandler<string>? UrlDetected;

    public void Start()
    {
        if (_cts is not null)
            return;
        // Le CTS est capturé dans une variable locale : Stop() peut nullifier le
        // champ pendant que la boucle fire-and-forget tourne encore. Lire le champ
        // à chaque itération exposait à NullReferenceException, et un Dispose()
        // dans Stop() à ObjectDisposedException sur le Token.
        var cts = new CancellationTokenSource();
        _cts = cts;
        AppServices.Current?.Logger.Info("Surveillance du presse-papiers démarrée.");
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var text = _readClipboard();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        // Trace unique de la première lecture utile : confirme
                        // que la boucle de surveillance lit bien le presse-papiers.
                        if (!_probeLogged)
                        {
                            _probeLogged = true;
                            var preview = text.Length <= 80 ? text : text[..80];
                            AppServices.Current?.Logger.Info($"Presse-papiers lu ({text.Length} caractères) : {preview}");
                        }
                        var url = UrlValidator.ExtractUrls(text).FirstOrDefault();
                        if (url is not null && url != _lastSeen)
                        {
                            _lastSeen = url;
                            AppServices.Current?.Logger.Info($"Lien détecté dans le presse-papiers : {url}");
                            UrlDetected?.Invoke(this, url);
                        }
                    }
                }
                catch
                {
                    // L'accès au presse-papiers peut échouer de façon transitoire.
                }
                try
                {
                    await Task.Delay(_interval, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, cts.Token);
    }

    public void Stop()
    {
        // Pas de Dispose : la boucle peut encore être en Task.Delay avec ce Token
        // au moment du cancel. Cancel() suffit à sortir la boucle proprement ;
        // le CTS non disposé est récupéré par le GC.
        _cts?.Cancel();
        _cts = null;
    }

    public void Dispose() => Stop();
}

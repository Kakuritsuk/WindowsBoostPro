using System.Diagnostics;
using System.Net;
using WindowsBoostPro.Core.Infrastructure;

namespace WindowsBoostPro.Core.Services;

public sealed record SpeedTestProgress(string Phase, double CurrentMbps, double Percent);

public sealed class SpeedTestResult
{
    public DateTime Time { get; init; } = DateTime.Now;
    public double PingMs { get; init; }
    public double JitterMs { get; init; }
    public double DownloadMbps { get; init; }
    public double UploadMbps { get; init; }
    public string Server { get; init; } = "speed.cloudflare.com";
}

/// <summary>
/// Teste de velocidade real usando os endpoints públicos de medição da Cloudflare.
/// Mede a capacidade disponível no momento — não altera a velocidade contratada.
/// </summary>
public sealed class SpeedTestService
{
    private const string Base = "https://speed.cloudflare.com";
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        MaxConnectionsPerServer = 16,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<SpeedTestResult> RunAsync(IProgress<SpeedTestProgress>? progress, CancellationToken ct)
    {
        Logger.Info("SpeedTest", "Iniciando teste de velocidade (Cloudflare).");
        // Latência HTTP (tempo até os cabeçalhos de uma resposta vazia)
        var lat = new List<double>();
        for (int i = 0; i < 10; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            using var resp = await Http.GetAsync($"{Base}/__down?bytes=0", HttpCompletionOption.ResponseHeadersRead, ct);
            sw.Stop();
            if (i > 0) lat.Add(sw.Elapsed.TotalMilliseconds); // descarta a 1ª (handshake TLS)
            progress?.Report(new SpeedTestProgress("Latência", 0, i * 10));
        }
        var ping = lat.Min();
        var jitter = lat.Count > 1 ? lat.Zip(lat.Skip(1), (a, b) => Math.Abs(b - a)).Average() : 0;

        var down = await MeasureAsync(true, TimeSpan.FromSeconds(10), progress, ct);
        var up = await MeasureAsync(false, TimeSpan.FromSeconds(8), progress, ct);

        var result = new SpeedTestResult { PingMs = ping, JitterMs = jitter, DownloadMbps = down, UploadMbps = up };
        Logger.Info("SpeedTest", $"Resultado: ping {ping:0} ms, download {down:0.0} Mbps, upload {up:0.0} Mbps");
        return result;
    }

    private static async Task<double> MeasureAsync(bool download, TimeSpan duration, IProgress<SpeedTestProgress>? progress, CancellationToken ct)
    {
        long total = 0;
        long measuredStart = 0;
        var warmup = TimeSpan.FromSeconds(1.5);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sw = Stopwatch.StartNew();
        var phase = download ? "Download" : "Upload";
        int workers = download ? 6 : 4;

        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
        {
            var buffer = new byte[81920];
            var payload = new byte[2 * 1024 * 1024];
            Random.Shared.NextBytes(payload);
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    if (download)
                    {
                        using var resp = await Http.GetAsync($"{Base}/__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, cts.Token);
                        await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
                        int n;
                        while ((n = await s.ReadAsync(buffer, cts.Token)) > 0) Interlocked.Add(ref total, n);
                    }
                    else
                    {
                        using var content = new CountingContent(payload, n => Interlocked.Add(ref total, n));
                        using var resp = await Http.PostAsync($"{Base}/__up", content, cts.Token);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Logger.Warn("SpeedTest", ex.Message); await Task.Delay(300); }
            }
        })).ToArray();

        double lastMbps = 0;
        bool warmed = false;
        while (sw.Elapsed < duration && !ct.IsCancellationRequested)
        {
            await Task.Delay(250, CancellationToken.None);
            if (!warmed && sw.Elapsed > warmup) { warmed = true; measuredStart = Interlocked.Read(ref total); }
            var elapsed = (sw.Elapsed - warmup).TotalSeconds;
            if (warmed && elapsed > 0)
                lastMbps = (Interlocked.Read(ref total) - measuredStart) * 8 / elapsed / 1_000_000;
            progress?.Report(new SpeedTestProgress(phase, lastMbps, Math.Min(100, sw.Elapsed.TotalSeconds / duration.TotalSeconds * 100)));
        }
        cts.Cancel();
        try { await Task.WhenAll(tasks); } catch { }
        ct.ThrowIfCancellationRequested();
        var measured = (sw.Elapsed - warmup).TotalSeconds;
        return measured > 0 ? (Interlocked.Read(ref total) - measuredStart) * 8 / measured / 1_000_000 : 0;
    }

    private sealed class CountingContent : HttpContent
    {
        private readonly byte[] _data;
        private readonly Action<int> _onBytes;
        public CountingContent(byte[] data, Action<int> onBytes)
        {
            _data = data; _onBytes = onBytes;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            const int chunk = 65536;
            for (int i = 0; i < _data.Length; i += chunk)
            {
                var n = Math.Min(chunk, _data.Length - i);
                await stream.WriteAsync(_data.AsMemory(i, n));
                _onBytes(n);
            }
        }

        protected override bool TryComputeLength(out long length) { length = _data.Length; return true; }
    }
}

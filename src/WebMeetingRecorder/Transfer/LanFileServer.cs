using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace WebMeetingRecorder;

internal enum RouteKind { Index, Guide, File, NotFound, MethodNotAllowed }

internal readonly record struct Route(RouteKind Kind, string? Id = null);

/// <summary>
/// 同じ Wi-Fi の iPhone へ録音を配る最小限の HTTP サーバー。
/// HttpListener は LAN 公開に管理者設定（URL ACL）が要るため、TcpListener で GET だけを処理する。
/// URL にはランダムなトークンを含め、プライベートアドレス以外からの接続は切断する。
/// </summary>
internal sealed class LanFileServer : IDisposable
{
    private const int MaxHeaderBytes = 8 * 1024;
    private const int MaxDiscardBodyBytes = 64 * 1024;
    private const int MaxConnections = 16;

    private readonly SemaphoreSlim connectionSlots = new(MaxConnections, MaxConnections);

    private readonly Func<IReadOnlyList<SendableRecording>> listProvider;
    private readonly IPAddress bindAddress;
    private readonly int preferredPort;
    private readonly object sync = new();

    private TcpListener? listener;
    private CancellationTokenSource? cts;
    private long lastActivityTicks = DateTime.UtcNow.Ticks;

    public LanFileServer(Func<IReadOnlyList<SendableRecording>> listProvider, IPAddress? bindAddress = null, int preferredPort = 8765)
    {
        this.listProvider = listProvider;
        this.bindAddress = bindAddress ?? IPAddress.Any;
        this.preferredPort = preferredPort;
        Token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>リクエストヘッダ（と捨てる本文）を受け取り終えるまでの制限時間。</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public string Token { get; }
    public int Port { get; private set; }
    public DateTime LastActivityUtc => new(Interlocked.Read(ref lastActivityTicks), DateTimeKind.Utc);

    /// <summary>送信の状況（UI 表示用）。スレッドプールから呼ばれる。</summary>
    public event EventHandler<string>? StatusChanged;

    public string BuildUrl(IPAddress ip) => $"http://{ip}:{Port}/{Token}/";

    public void Start()
    {
        lock (sync)
        {
            if (listener != null) return;
            var l = TryListen(preferredPort) ?? TryListen(0) ?? throw new InvalidOperationException("待ち受けを開始できませんでした。");
            listener = l;
            Port = ((IPEndPoint)l.LocalEndpoint).Port;
            cts = new CancellationTokenSource();
            Touch();
            _ = AcceptLoopAsync(l, cts.Token);
        }
    }

    public void Stop()
    {
        lock (sync)
        {
            cts?.Cancel();
            listener?.Stop();
            cts?.Dispose();
            cts = null;
            listener = null;
        }
    }

    public void Dispose() => Stop();

    private TcpListener? TryListen(int port)
    {
        var l = new TcpListener(bindAddress, port) { ExclusiveAddressUse = true };
        try
        {
            l.Start();
            return l;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private async Task AcceptLoopAsync(TcpListener l, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await l.AcceptTcpClientAsync(ct);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            // 同時接続数を制限する（大量の接続で資源を食いつぶされないように）。上限を超えた接続はすぐ閉じる
            if (!connectionSlots.Wait(0))
            {
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await HandleClientAsync(client, ct); }
                finally { connectionSlots.Release(); }
            });
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                if (client.Client.RemoteEndPoint is not IPEndPoint remote || !NetworkAddress.IsPrivate(remote.Address))
                    return; // LAN 外からは応答せずに切断

                var stream = client.GetStream();

                // 何も送ってこない接続を待ち続けないよう、リクエストの受信には制限時間を設ける
                (string Method, string Path)? request;
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    readCts.CancelAfter(RequestTimeout);
                    request = await ReadRequestAsync(stream, readCts.Token);
                }
                if (request == null)
                {
                    await WriteTextAsync(stream, 400, "Bad Request", "text/plain", "Bad Request", ct);
                    return;
                }

                var route = ParseRoute(request.Value.Method, request.Value.Path, Token);
                // トークンが合うときだけ「操作あり」とみなす（無関係な接続で自動停止が延びないように）
                if (route.Kind is RouteKind.Index or RouteKind.Guide or RouteKind.File)
                    Touch();
                switch (route.Kind)
                {
                    case RouteKind.Index:
                        await WriteTextAsync(stream, 200, "OK", "text/html", PhonePages.RenderIndex(listProvider(), Token), ct);
                        break;
                    case RouteKind.Guide:
                        await WriteTextAsync(stream, 200, "OK", "text/html", PhonePages.RenderGuide(Token), ct);
                        break;
                    case RouteKind.File:
                        await SendFileAsync(stream, route.Id!, ct);
                        break;
                    case RouteKind.MethodNotAllowed:
                        await WriteTextAsync(stream, 405, "Method Not Allowed", "text/plain", "Method Not Allowed", ct);
                        break;
                    default:
                        await WriteTextAsync(stream, 404, "Not Found", "text/plain", "Not Found", ct);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // 相手の切断・停止による中断は無視する
            }
        }
    }

    private async Task SendFileAsync(NetworkStream stream, string id, CancellationToken ct)
    {
        // 番号ではなく録音日時の ID で探す（一覧を開いた後に録音が増えても、タップした録音を返すため）
        var item = listProvider().FirstOrDefault(r => r.Id == id);
        if (item == null)
        {
            await WriteTextAsync(stream, 404, "Not Found", "text/plain", "Not Found", ct);
            return;
        }
        FileStream fs;
        try
        {
            fs = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            await WriteTextAsync(stream, 404, "Not Found", "text/plain", "Not Found", ct);
            return;
        }

        await using (fs)
        {
            string header =
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: audio/mpeg\r\n" +
                $"Content-Length: {fs.Length}\r\n" +
                $"Content-Disposition: {ContentDisposition(item.DownloadName)}\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n";
            Raise($"{item.DownloadName} を送信中...");
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct);
                await fs.CopyToAsync(stream, ct);
                await stream.FlushAsync(ct);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                Raise("送信が中断されました");
                throw;
            }
            Raise($"{item.DownloadName} を送信しました");
        }
    }

    public static Route ParseRoute(string method, string path, string token)
    {
        int q = path.IndexOf('?');
        if (q >= 0) path = path[..q];

        string prefix = "/" + token + "/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return new Route(RouteKind.NotFound);
        if (method != "GET") return new Route(RouteKind.MethodNotAllowed);

        string rest = path[prefix.Length..];
        if (rest.Length == 0) return new Route(RouteKind.Index);
        if (rest == "guide") return new Route(RouteKind.Guide);
        if (rest.Length == 2 + 14 && rest.StartsWith("f/", StringComparison.Ordinal) && rest.Skip(2).All(char.IsAsciiDigit))
            return new Route(RouteKind.File, rest[2..]);
        return new Route(RouteKind.NotFound);
    }

    /// <summary>日本語のファイル名を Safari に正しく渡すため、RFC 5987 形式（filename*）と ASCII の代替名を付ける。</summary>
    public static string ContentDisposition(string downloadName)
    {
        var ascii = new StringBuilder();
        foreach (char c in downloadName)
            ascii.Append(c is >= ' ' and < (char)127 and not '"' and not '\\' ? c : '_');
        string encoded = Uri.EscapeDataString(downloadName);
        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{encoded}";
    }

    private static async Task<(string Method, string Path)?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        int length = 0;
        int end;
        while ((end = IndexOfHeaderEnd(buffer, length)) < 0)
        {
            if (length == buffer.Length) return null;
            int n = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (n == 0) return null;
            length += n;
        }

        string head = Encoding.ASCII.GetString(buffer, 0, end);
        var lines = head.Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return null;

        // 本文付きのリクエスト（POST 等）は、読み捨ててから応答する（未読のまま閉じると相手側でエラーになるため）
        long contentLength = 0;
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                long.TryParse(line[(colon + 1)..].Trim(), out contentLength);
        }
        long remaining = Math.Min(contentLength, MaxDiscardBodyBytes) - (length - (end + 4));
        var trash = new byte[4096];
        while (remaining > 0)
        {
            int n = await stream.ReadAsync(trash.AsMemory(0, (int)Math.Min(trash.Length, remaining)), ct);
            if (n == 0) break;
            remaining -= n;
        }

        return (parts[0], parts[1]);
    }

    private static int IndexOfHeaderEnd(byte[] buffer, int length)
    {
        for (int i = 3; i < length; i++)
            if (buffer[i - 3] == '\r' && buffer[i - 2] == '\n' && buffer[i - 1] == '\r' && buffer[i] == '\n')
                return i - 3;
        return -1;
    }

    private static async Task WriteTextAsync(NetworkStream stream, int status, string reason, string contentType, string body, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        string header =
            $"HTTP/1.1 {status} {reason}\r\n" +
            $"Content-Type: {contentType}; charset=utf-8\r\n" +
            $"Content-Length: {bytes.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    private void Touch() => Interlocked.Exchange(ref lastActivityTicks, DateTime.UtcNow.Ticks);

    private void Raise(string message) => StatusChanged?.Invoke(this, message);
}

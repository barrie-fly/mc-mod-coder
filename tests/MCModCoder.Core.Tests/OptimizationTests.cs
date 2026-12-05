using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using MCModCoder.Core.Remote;
using MCModCoder.Core.Services;
using Xunit;

namespace MCModCoder.Core.Tests;

/// <summary>下载断点续传 / 全局搜索剪枝与取消等优化点的回归测试。</summary>
public class OptimizationTests
{
    // ---------- 下载：断点续传 ----------

    [Fact]
    public async Task 下载_复用已有part并只请求剩余区间()
    {
        var body = MakeBody(200_000);
        using var server = new MiniHttpServer(body, supportRange: true);
        var dir = TestSupport.CreateTempDir();
        try
        {
            var dest = Path.Combine(dir, "model.jar");
            // 上次中断留下前 50000 字节
            await File.WriteAllBytesAsync(dest + ".part", body[..50_000]);

            var progress = new SyncProgress();
            await DownloadService.DownloadFileAsync(server.Url, dest, null, progress, default, body.Length);

            Assert.Equal(body, await File.ReadAllBytesAsync(dest));
            Assert.Equal(50_000, server.LastRangeStart);
            Assert.Equal(1, server.SuccessRequests);
            Assert.False(File.Exists(dest + ".part"));
            Assert.NotEmpty(progress.Values);
            Assert.Equal(1.0, progress.Values[^1]);
            Assert.True(IsNonDecreasing(progress.Values), "进度不应回退");
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    [Fact]
    public async Task 下载_服务器不支持Range时整包覆盖()
    {
        var body = MakeBody(80_000);
        using var server = new MiniHttpServer(body, supportRange: false);
        var dir = TestSupport.CreateTempDir();
        try
        {
            var dest = Path.Combine(dir, "pack.zip");
            await File.WriteAllBytesAsync(dest + ".part", new byte[10_000]); // 无效半截

            await DownloadService.DownloadFileAsync(server.Url, dest, null, null, default, body.Length);

            Assert.Equal(body, await File.ReadAllBytesAsync(dest));
            Assert.False(File.Exists(dest + ".part"));
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    [Fact]
    public async Task 下载_SHA1不匹配删除临时文件()
    {
        var body = MakeBody(20_000);
        using var server = new MiniHttpServer(body);
        var dir = TestSupport.CreateTempDir();
        try
        {
            var dest = Path.Combine(dir, "bad.jar");

            await Assert.ThrowsAsync<RemoteRequestException>(
                () => DownloadService.DownloadFileAsync(server.Url, dest, new string('0', 40), null));

            Assert.False(File.Exists(dest));
            Assert.False(File.Exists(dest + ".part"));
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    [Fact]
    public async Task 下载_SHA1匹配时落盘()
    {
        var body = MakeBody(30_000);
        using var server = new MiniHttpServer(body);
        var dir = TestSupport.CreateTempDir();
        try
        {
            var dest = Path.Combine(dir, "ok.jar");
            var sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(body));

            await DownloadService.DownloadFileAsync(server.Url, dest, sha1, null, default, body.Length);

            Assert.Equal(body, await File.ReadAllBytesAsync(dest));
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    // ---------- 全局搜索：剪枝 / 取消 ----------

    [Fact]
    public void 搜索_跳过构建产物目录并命中小写源码()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var project = TestSupport.NewProject(root);
            var src = Path.Combine(root, "src", "main", "java", "com", "demo");
            var bin = Path.Combine(root, "src", "bin");
            Directory.CreateDirectory(src);
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(src, "RubySword.java"), "class RubySword { String gem = \"MagicGem\"; }");
            File.WriteAllText(Path.Combine(bin, "Junk.java"), "class Junk { String gem = \"MagicGem\"; }");

            var hits = WorkspaceSearch.Search(project, "MagicGem", 20);

            Assert.Contains(hits, h => h.FilePath?.EndsWith("RubySword.java", StringComparison.OrdinalIgnoreCase) == true);
            Assert.DoesNotContain(hits, h => h.FilePath?.EndsWith("Junk.java", StringComparison.OrdinalIgnoreCase) == true);
        }
        finally { TestSupport.DeleteTempDir(root); }
    }

    [Fact]
    public void 搜索_已取消的令牌立即抛出()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => WorkspaceSearch.Search(null, "AI", 10, cts.Token));
    }

    [Fact]
    public void 搜索_空关键词返回空列表()
    {
        Assert.Empty(WorkspaceSearch.Search(null, "  ", 10));
    }

    // ---------- 原子写入 ----------

    [Fact]
    public void 安全写入_保留上一版备份且不留tmp()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var file = Path.Combine(dir, "save.json");
            MCModCoder.Core.IO.SafeFile.WriteAllText(file, "v1");
            MCModCoder.Core.IO.SafeFile.WriteAllText(file, "v2");

            Assert.Equal("v2", File.ReadAllText(file));
            Assert.Equal("v1", File.ReadAllText(file + ".bak"));
            Assert.False(File.Exists(file + ".tmp"));
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    [Fact]
    public void 安全写入_关闭备份时只原子覆盖()
    {
        var dir = TestSupport.CreateTempDir();
        try
        {
            var file = Path.Combine(dir, "code.java");
            MCModCoder.Core.IO.SafeFile.WriteAllText(file, "class A {}", backup: false);
            MCModCoder.Core.IO.SafeFile.WriteAllText(file, "class B {}", backup: false);

            Assert.Equal("class B {}", File.ReadAllText(file));
            Assert.False(File.Exists(file + ".bak"));
            Assert.False(File.Exists(file + ".tmp"));
        }
        finally { TestSupport.DeleteTempDir(dir); }
    }

    // ---------- 辅助 ----------

    private static byte[] MakeBody(int size)
    {
        var body = new byte[size];
        for (var i = 0; i < size; i++) body[i] = (byte)(i * 31 % 251);
        return body;
    }

    private static bool IsNonDecreasing(List<double> values)
    {
        for (var i = 1; i < values.Count; i++)
            if (values[i] < values[i - 1] - 1e-9) return false;
        return true;
    }

    private sealed class SyncProgress : IProgress<double>
    {
        public List<double> Values { get; } = new();
        public void Report(double value) => Values.Add(value);
    }

    /// <summary>
    /// 极简本地 HTTP 服务：用于验证 Range 续传 / 200 整包 / 206 分段，
    /// 不依赖管理员权限或 URL ACL（比 HttpListener 更适合单测）。
    /// </summary>
    private sealed class MiniHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly byte[] _body;
        private readonly bool _supportRange;

        public int Requests;
        public int SuccessRequests;
        public int LastRangeStart = -1;

        public MiniHttpServer(byte[] body, bool supportRange = true)
        {
            _body = body;
            _supportRange = supportRange;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public string Url =>
            $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/file.bin";

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(ct); }
                catch (OperationCanceledException) { return; }
                catch { return; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var header = await ReadHeaderAsync(stream);
                if (header.Length == 0) return;

                Interlocked.Increment(ref Requests);
                var match = Regex.Match(header, @"Range:\s*bytes=(\d+)-", RegexOptions.IgnoreCase);
                var start = 0;
                if (match.Success)
                {
                    start = int.Parse(match.Groups[1].Value);
                    LastRangeStart = start;
                }

                if (_supportRange && match.Success)
                {
                    if (start >= _body.Length)
                    {
                        await WriteAsync(stream,
                            "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        return;
                    }

                    var slice = _body[start..];
                    Interlocked.Increment(ref SuccessRequests);
                    await WriteAsync(stream,
                        $"HTTP/1.1 206 Partial Content\r\nContent-Length: {slice.Length}\r\n" +
                        $"Content-Range: bytes {start}-{_body.Length - 1}/{_body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(slice);
                }
                else
                {
                    Interlocked.Increment(ref SuccessRequests);
                    await WriteAsync(stream,
                        $"HTTP/1.1 200 OK\r\nContent-Length: {_body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(_body);
                }
            }
        }

        private static async Task<string> ReadHeaderAsync(NetworkStream stream)
        {
            var buffer = new byte[2048];
            using var ms = new MemoryStream();
            while (ms.Length < 64 * 1024)
            {
                var read = await stream.ReadAsync(buffer);
                if (read <= 0) break;
                ms.Write(buffer, 0, read);
                var text = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                if (text.Contains("\r\n\r\n", StringComparison.Ordinal)) return text;
            }
            return Encoding.ASCII.GetString(ms.ToArray());
        }

        private static Task WriteAsync(NetworkStream stream, string text) =>
            stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }
}

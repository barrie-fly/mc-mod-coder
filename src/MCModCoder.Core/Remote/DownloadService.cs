using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace MCModCoder.Core.Remote;

/// <summary>文件下载服务（断点续传 + 重试 + SHA1 校验）</summary>
public static class DownloadService
{
    /// <summary>单次读取超过该时长没有任何数据，判定连接假死并重试（慢速但持续有数据不受影响）。</summary>
    private static readonly TimeSpan ReadIdleTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 下载文件到指定路径。先下载到 destPath+".part"，成功后改名覆盖；
    /// 失败重试时会用 HTTP Range 从断点继续（不再从 0 重下）；
    /// 最多重试 3 次（指数退避 1s/2s/4s）；expectedSha1 非空时校验，不匹配则删除临时文件并抛出异常。
    /// <paramref name="expectedSize"/> 为已知文件大小时用于完整性校验与进度计算；0 表示未知。
    /// progress 上报 0~1 进度（未知长度按已收到字节 / 估算值）。
    /// </summary>
    public static async Task DownloadFileAsync(string url, string destPath, string? expectedSha1,
        IProgress<double>? progress, CancellationToken ct = default, long expectedSize = 0)
    {
        var tempPath = destPath + ".part";
        try
        {
            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // 目标文件已完整且校验通过：直接完成，避免重复下载
            if (!string.IsNullOrEmpty(expectedSha1) && File.Exists(destPath))
            {
                try
                {
                    if (string.Equals(await ComputeSha1Async(destPath, ct), expectedSha1, StringComparison.OrdinalIgnoreCase))
                    {
                        progress?.Report(1.0);
                        return;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 读取失败按未完成处理 */ }
            }

            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await DownloadOnceAsync(url, tempPath, expectedSize, progress, ct);
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // 保留 .part：用户取消后重试可继续
                    throw;
                }
                catch (RemoteRequestException) { throw; }
                catch
                {
                    // 最多重试 3 次，指数退避 1s/2s/4s；.part 保留供 Range 续传
                    if (attempt >= 3) throw;
                    // 传入 ct：取消时立即结束退避，而不是继续等满 4 秒
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
                }
            }

            // SHA1 校验：不匹配时删除临时文件，避免下次续传继续拼接错误内容
            if (!string.IsNullOrEmpty(expectedSha1))
            {
                var actual = await ComputeSha1Async(tempPath, ct);
                if (!string.Equals(actual, expectedSha1, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(tempPath);
                    throw new RemoteRequestException($"SHA1 校验失败：{Path.GetFileName(destPath)}（来源文件可能已更新）");
                }
            }

            File.Move(tempPath, destPath, true);
        }
        catch (RemoteRequestException) { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new RemoteRequestException("网络请求超时，请检查网络连接"); }
        catch (TimeoutException) { throw new RemoteRequestException("下载长时间无数据（连接假死），请检查网络后重试"); }
        catch (HttpRequestException ex) { throw new RemoteRequestException($"网络请求失败：{ex.Message}"); }
    }

    /// <summary>计算文件 SHA1（十六进制大写字符串）</summary>
    public static async Task<string> ComputeSha1Async(string filePath, CancellationToken ct = default)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA1.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash);
    }

    /// <summary>单次下载尝试（失败时由调用方重试，已写入的 .part 保留用于续传）</summary>
    private static async Task DownloadOnceAsync(string url, string tempPath, long expectedSize,
        IProgress<double>? progress, CancellationToken ct)
    {
        long have = 0;
        try { if (File.Exists(tempPath)) have = new FileInfo(tempPath).Length; } catch { }

        // 已知大小且已经下完：无需再发请求
        if (expectedSize > 0 && have == expectedSize)
        {
            progress?.Report(1.0);
            return;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
        using var resp = await RemoteHttp.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

        if (have > 0 && resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // 服务器认为已到文件末尾：大小吻合就算完成，否则临时文件已失效，从头下载
            var len = expectedSize > 0 ? expectedSize : have;
            if (have >= len)
            {
                progress?.Report(1.0);
                return;
            }
            TryDelete(tempPath);
            have = 0;
            throw new IOException("服务器拒绝了续传区间，已清理临时文件重新下载");
        }

        resp.EnsureSuccessStatusCode();

        // 服务器不支持 Range（返回 200 整包）：只能从头覆盖写入
        if (have > 0 && resp.StatusCode == HttpStatusCode.OK)
            have = 0;

        long total = 0;
        var contentLength = resp.Content.Headers.ContentLength;
        if (resp.StatusCode == HttpStatusCode.PartialContent)
        {
            var rangeTotal = resp.Content.Headers.ContentRange?.Length;
            if (rangeTotal is > 0) total = rangeTotal.Value;
            else if (contentLength is > 0) total = have + contentLength.Value;
        }
        else if (contentLength is > 0) total = contentLength.Value;
        if (total <= 0 && expectedSize > 0) total = expectedSize;

        const long unknownEstimate = 16 * 1024 * 1024; // 未知长度时的估算总大小（16MB）
        long received = 0;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        await using var fs = new FileStream(tempPath, have > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        while (true)
        {
            // 半路断流 / 假死连接：60 秒内暴露，交给上层 Range 续传
            var read = await stream.ReadAsync(buffer, ct).AsTask().WaitAsync(ReadIdleTimeout, ct);
            if (read <= 0) break;

            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            received += read;
            if (progress != null)
            {
                var done = have + received;
                var p = total > 0 ? (double)done / total : (double)done / Math.Max(unknownEstimate, done);
                progress.Report(Math.Min(p, 0.99));
            }
        }
        await fs.FlushAsync(ct);

        var finalLength = have + received;
        if (total > 0 && finalLength < total)
            throw new IOException($"连接提前结束（{finalLength:N0} / {total:N0} 字节）");

        progress?.Report(1.0);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

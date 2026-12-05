using System.Text;

namespace MCModCoder.Core.IO;

/// <summary>
/// 安全的文件写入：先写同目录临时文件，成功后再原子替换目标文件。
/// 避免程序崩溃 / 断电时把已有存档截断成半截 JSON；可选保留上一版为 .bak。
/// </summary>
public static class SafeFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static int _seq;

    /// <summary>
    /// 原子写入文本文件。backup=true 时把旧内容备份为 &lt;path&gt;.bak（仅保留最近一版）。
    /// 临时文件写在目标同目录，确保替换发生在同一卷上。
    /// </summary>
    public static void WriteAllText(string path, string content, bool backup = true)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("文件路径不能为空。", nameof(path));

        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // 唯一临时名：同一路径并发保存（下载历史/编辑器/项目文件）时不会互相覆盖或抢占
        var tmp = $"{full}.{Environment.ProcessId}.{Interlocked.Increment(ref _seq)}.tmp";
        try
        {
            File.WriteAllText(tmp, content, Utf8NoBom);

            if (backup && File.Exists(full))
            {
                try { File.Copy(full, full + ".bak", overwrite: true); }
                catch { /* 备份失败不影响主流程 */ }
            }

            File.Move(tmp, full, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* 清理失败忽略 */ }
            throw;
        }
    }
}

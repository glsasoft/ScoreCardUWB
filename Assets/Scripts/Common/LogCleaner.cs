using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// 启动后在后台清理超过保留天数的本机日志与调试录制，长期运行不会把磁盘写满。
/// 只按文件最后修改时间判断；今天仍在写的文件不会被删。
/// </summary>
public static class LogCleaner
{
    public const int RetentionDays = 90;

    public static void RunAsync()
    {
        string root = Application.persistentDataPath;
        Task.Run(() =>
        {
            try
            {
                DateTime cutoff = DateTime.Now.AddDays(-RetentionDays);
                int deleted = 0;
                long freed = 0;

                // 旧版单文件日志已被按天日志取代
                DeleteFile(Path.Combine(root, "PIU_Log.txt"), ref deleted, ref freed);
                DeleteFile(Path.Combine(root, "PIU_LastLog.txt"), ref deleted, ref freed);

                CleanDir(Path.Combine(root, FileLogger.LogDirName), "*" + FileLogger.LogFileExt, false, cutoff, ref deleted, ref freed);
                CleanDir(Path.Combine(root, "uwb_records"), "*.*", true, cutoff, ref deleted, ref freed);
                CleanDir(Path.Combine(root, "fps_profile"), "*.jsonl", false, cutoff, ref deleted, ref freed);

                Debug.Log($"[LogCleaner] 保留 {RetentionDays} 天，已删除 {deleted} 个文件，释放 {freed / 1048576.0:0.0} MB");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LogCleaner] 清理失败: " + e.Message);
            }
        });
    }

    static void CleanDir(string dir, string pattern, bool recursive, DateTime cutoff, ref int deleted, ref long freed)
    {
        if (!Directory.Exists(dir))
            return;
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        foreach (string path in Directory.GetFiles(dir, pattern, option))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.LastWriteTime >= cutoff)
                    continue;
                long size = info.Length;
                info.Delete();
                deleted++;
                freed += size;
            }
            catch (Exception)
            {
                // 文件被占用等情况下次启动再清
            }
        }
    }

    static void DeleteFile(string path, ref int deleted, ref long freed)
    {
        try
        {
            if (!File.Exists(path))
                return;
            long size = new FileInfo(path).Length;
            File.Delete(path);
            deleted++;
            freed += size;
        }
        catch (Exception)
        {
        }
    }
}

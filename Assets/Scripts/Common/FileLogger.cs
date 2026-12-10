using System.IO;
using System.Threading;
using System.Collections.Concurrent;
using UnityEngine;
using UnityEngine.Scripting;

[Preserve]
public class FileLogger
{
    private static ConcurrentQueue<LogData> _logQueue = new ConcurrentQueue<LogData>();
    private static Thread _writeThread;
    private static bool _isRunning = true;
    private static string _logDir;
    private static readonly object _fileLock = new object();

    private struct LogData
    {
        public string message;
        public string stackTrace;
        public LogType logType;
        public string timeStamp;
        public System.DateTime day;
    }

    /// <summary>按天分文件：persistentDataPath/Logs/PIU_yyyyMMdd.log，跨天自动换新文件。</summary>
    public const string LogDirName = "Logs";
    public const string LogFilePrefix = "PIU_";
    public const string LogFileExt = ".log";

    private static string PathOfDay(System.DateTime day)
    {
        return Path.Combine(_logDir, LogFilePrefix + day.ToString("yyyyMMdd") + LogFileExt);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Initialize()
    {
        if (Application.isEditor)
            return;

        _logDir = Path.Combine(Application.persistentDataPath, LogDirName);
        Directory.CreateDirectory(_logDir);
        LogCleaner.RunAsync();

        _writeThread = new Thread(WriteLogToFile)
        {
            IsBackground = true,
            Priority = System.Threading.ThreadPriority.BelowNormal
        };
        _writeThread.Start();

        Application.logMessageReceivedThreaded += HandleUnityLog;
        Application.quitting += () => 
        {
            Application.logMessageReceivedThreaded -= HandleUnityLog;
            _isRunning = false;
            _writeThread?.Join(1000);
        };
    }

    private static void HandleUnityLog(string condition, string stackTrace, LogType type)
    {
        _logQueue.Enqueue(new LogData
        {
            message = condition,
            stackTrace = stackTrace,
            logType = type,
            timeStamp = System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
            day = System.DateTime.Now.Date
        });
    }

    private static void WriteLogToFile()
    {
        StreamWriter writer = null;
        System.DateTime writerDay = System.DateTime.MinValue;
        try
        {
            while (_isRunning || !_logQueue.IsEmpty)
            {
                if (_logQueue.TryDequeue(out LogData log))
                {
                    lock (_fileLock)
                    {
                        if (writer == null || writerDay != log.day)
                        {
                            writer?.Dispose();
                            writer = new StreamWriter(PathOfDay(log.day), true, new System.Text.UTF8Encoding(false));
                            writerDay = log.day;
                        }

                        string logEntry = $"[{log.timeStamp}] [{log.logType}] {log.message}";
                        if (log.logType == LogType.Error || log.logType == LogType.Exception)
                        {
                            logEntry += $"\nStackTrace: {log.stackTrace}";
                        }

                        writer.WriteLine(logEntry);
                        if (_logQueue.Count % 10 == 0)
                        {
                            writer.Flush();
                        }
                    }
                }
                else
                {
                    writer?.Flush();
                    Thread.Sleep(10);
                }
            }
            writer?.Flush();
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"FileLogger error: {ex.Message}");
        }
        finally
        {
            writer?.Dispose();
        }
    }
}

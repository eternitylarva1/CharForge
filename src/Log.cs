using System;
using System.IO;
using Godot;

namespace CharForge;

/// <summary>极简日志：同时进 godot.log 和自己的 CharForge.log，方便无人值守排查。</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _file;

    public static void Init() { try { FilePath(); } catch { } }

    private static string FilePath()
    {
        if (_file != null) return _file;
        try
        {
            var appData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData);
            var dir = Path.Combine(appData, "SlayTheSpire2", "logs");
            Directory.CreateDirectory(dir);
            _file = Path.Combine(dir, "CharForge.log");
        }
        catch
        {
            _file = Path.Combine(AppContext.BaseDirectory, "CharForge.log");
        }
        return _file;
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);

    private static void Write(string level, string msg)
    {
        try
        {
            var line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {msg}";
            GD.Print($"[CharForge] {msg}");
            lock (Gate) File.AppendAllText(FilePath(), line + "\n");
        }
        catch
        {
            // 日志失败不影响游戏
        }
    }
}

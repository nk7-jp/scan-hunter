using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

namespace ScanHunter.App.Services;

/// <summary>保存先のフォルダーを開く。</summary>
public static class FolderOpener
{
    // プログラムは場所まで指定する
    internal static string Program => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
        : OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open";

    /// <summary>フォルダーを開いて、このファイルを選んだ状態にする。</summary>
    public static void Reveal(string file)
    {
        var info = OperatingSystem.IsWindows() ? new ProcessStartInfo(Program, $"/select,\"{file}\"")
            : OperatingSystem.IsMacOS() ? new ProcessStartInfo(Program, ["-R", file])
            : new ProcessStartInfo(Program, [Path.GetDirectoryName(file)!]);
        Process.Start(info)?.Dispose();
    }

    /// <summary>まだ開いていなければ開く。Mac の open は、開いているウィンドウがあればそれを使う。</summary>
    public static void OpenIfClosed(string folder)
    {
        if (OperatingSystem.IsWindows() && IsOpenInExplorer(folder)) return;
        var info = new ProcessStartInfo(Program);
        info.ArgumentList.Add(Path.GetFullPath(folder));
        Process.Start(info)?.Dispose();
    }

    /// <summary>エクスプローラーのどれかのウィンドウ（タブ）が、このフォルダーを表示しているか。分からなければ false</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static bool IsOpenInExplorer(string folder)
    {
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type) return false;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic windows = shell.Windows()!;
            for (var i = 0; i < (int)windows!.Count; i++)
            {
                var window = windows.Item(i);
                if (window != null && SameFolder((string?)window!.LocationURL, folder)) return true;
            }
        }
        catch (Exception e) when (e is COMException or RuntimeBinderException or InvalidCastException) { }
        return false;
    }

    internal static bool SameFolder(string? url, string folder) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.IsFile &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(u.LocalPath)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase);
}

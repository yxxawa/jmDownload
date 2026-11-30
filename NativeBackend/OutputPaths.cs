using System.IO;

namespace DesktopShell.NativeBackend;

internal static class OutputPaths
{
    // Path.GetFullPath alone doesn't resolve filesystem links. Walk the output tree
    // from its trusted root and never follow a link already present at a component.
    internal static string Child(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) throw new InvalidDataException("输出路径为空");
        relative = relative.Replace('\\', '/');
        var parts = relative.Split('/');
        if (Path.IsPathRooted(relative) || parts.Any(p => p.Length == 0 || p is "." or ".." ||
            p.Contains(':') || p.Any(char.IsControl) || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            (OperatingSystem.IsWindows() && (p.EndsWith('.') || p.EndsWith(' ') ||
             System.Text.RegularExpressions.Regex.IsMatch(p, @"^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))))
            throw new InvalidDataException("输出路径包含不支持的名称");
        string current = Path.GetFullPath(root);
        CheckLink(current);
        foreach (var part in parts) { current = Path.Combine(current, part); CheckLink(current); }
        return current;
    }

    internal static void CheckLink(string path)
    {
        try { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("拒绝使用链接作为输出路径"); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}

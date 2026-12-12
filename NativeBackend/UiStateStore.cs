using System.IO;
using System.Text.Json;

namespace DesktopShell.NativeBackend;

// Browser storage changes origin on each native backend restart. Persist only
// non-secret user preferences/history here; never accept connection credentials.
internal sealed class UiStateStore(string dataRoot)
{
    private readonly object _sync = new();
    private readonly string _path = Path.Combine(dataRoot, "ui-state.json");
    private static readonly HashSet<string> Keys = [
        "jm-draft-v1", "jm-recent-v2", "jm-history-v2", "jm-history-dismissed-v1", "jm-logs-v2",
        "jm-theme-v2", "jm-motion-v1", "jm-layout-v1", "jm-search-sort-v1",
        "jm-search-time-v1", "jm-reader-theme-v1", "jm-haptics-v1"
    ];
    internal Dictionary<string, string> Read()
    {
        lock (_sync)
        {
            if (!File.Exists(_path)) return [];
            return (JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? [])
                .Where(p => Keys.Contains(p.Key)).ToDictionary();
        }
    }
    internal void Merge(Dictionary<string, string> updates)
    {
        if (updates.Count > Keys.Count || updates.Any(p => !Keys.Contains(p.Key) || p.Value is null || p.Value.Length > 512 * 1024))
            throw new ArgumentException("无效的界面状态");
        lock (_sync)
        {
            var current = Read();
            foreach (var (key, value) in updates) current[key] = value;
            var tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(tmp, JsonSerializer.Serialize(current)); File.Move(tmp, _path, true); }
            finally { File.Delete(tmp); }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

// ---------------------------------------------------------------------------
// 共享包体 · 渠道数据与文件操作
// 官服与 B 服只有少量登录组件（SDK）不同。这里把两个渠道各自不同的文件保存在
// 独立的组件仓库中，并用 NTFS 硬链接把它们映射进同一个游戏目录。切换渠道只
// 需要替换这些硬链接（同卷瞬时完成，不复制大文件）。
// ---------------------------------------------------------------------------

sealed class FileMeta {
    public string md5 { get; set; }
    public long size { get; set; }
}

sealed class PlanGame {
    public string title { get; set; }
    public string exe { get; set; }
    public string dir { get; set; }
    public List<string> legacyDirs { get; set; }
    public bool installed { get; set; }
    public bool biliEnabled { get; set; }
    public string baseChannel { get; set; }
    public string version { get; set; }
    public List<string> bundles { get; set; }
    public Dictionary<string, List<string>> identities { get; set; }
    public Dictionary<string, List<string>> gameIds { get; set; }
    public List<string> processNames { get; set; }
    public string packFile { get; set; }
    public Dictionary<string, string> configUrl { get; set; }
    public Dictionary<string, string> backupUrl { get; set; }
}

sealed class PlanExtra {
    public int uid { get; set; }
    public string game { get; set; }
    public string channel { get; set; }
    public string dir { get; set; }
    public string identity { get; set; }
    public string gameId { get; set; }
    public string resId { get; set; }
    public string name { get; set; }
    public bool installed { get; set; }
    public string version { get; set; }
    public List<string> bundles { get; set; }
}

sealed class ChannelPlan {
    public int schema { get; set; }
    public string launcherRoot { get; set; }
    public string launcherVersion { get; set; }
    public bool adaptive { get; set; }
    public string baseChannel { get; set; }
    public Dictionary<string, PlanGame> games { get; set; }
    public List<PlanExtra> extras { get; set; }
}

sealed class ExtraItem {
    public int uid { get; set; }
    public string game { get; set; }
    public string channel { get; set; }
    public string dir { get; set; }
    public string identity { get; set; }
    public string gameId { get; set; }
    public string resId { get; set; }
    public string name { get; set; }
}

sealed class ExtrasFile {
    public int schema { get; set; }
    public int nextUid { get; set; }
    public List<ExtraItem> items { get; set; }
}

// v1.4 起 B 服入口改为按需添加。设置保存在启动器目录 KuroBiliBackup\features.json。
sealed class FeaturesFile {
    public int schema { get; set; }
    public bool wwBili { get; set; }
    public bool pgrBili { get; set; }
    // 是否在启动器中显示对应的官方入口（默认显示；仅在该游戏启用 B 服时允许隐藏）。
    public bool? wwOfficial { get; set; }
    public bool? pgrOfficial { get; set; }
}

static class FeaturesStore {
    internal static string PathFor(string root) { return Path.Combine(root, "KuroBiliBackup", "features.json"); }
    internal static string AppliedPathFor(string root) { return Path.Combine(root, "KuroBiliBackup", "features.applied.json"); }
    static FeaturesFile Normalize(FeaturesFile f) {
        if (f == null) f = new FeaturesFile();
        if (f.wwOfficial == null) f.wwOfficial = true;
        if (f.pgrOfficial == null) f.pgrOfficial = true;
        if (!f.wwBili) f.wwOfficial = true;
        if (!f.pgrBili) f.pgrOfficial = true;
        f.schema = 2;
        return f;
    }
    internal static FeaturesFile Load(string root) {
        FeaturesFile f = null;
        string path = PathFor(root);
        try {
            if (File.Exists(path)) f = ChanFiles.ReadJson<FeaturesFile>(path);
        } catch { f = null; }
        if (f == null) {
            f = new FeaturesFile();
            // 从 v1.3 升级：旧版本默认写入过两个 B 服入口时保留其已启用状态。
            try {
                string plan = Path.Combine(root, "KuroBiliBackup", "channels", "plan.json");
                if (File.Exists(plan)) {
                    var map = ChanFiles.ReadMap(plan);
                    object schema; int n = 0;
                    if (map != null && map.TryGetValue("schema", out schema) && schema != null && int.TryParse(Convert.ToString(schema), out n) && n < 3) {
                        f.wwBili = true; f.pgrBili = true;
                    }
                }
            } catch { }
        }
        return Normalize(f);
    }
    internal static FeaturesFile LoadApplied(string root) {
        try { if (File.Exists(AppliedPathFor(root))) return Normalize(ChanFiles.ReadJson<FeaturesFile>(AppliedPathFor(root))); } catch { }
        return Load(root);
    }
    internal static void Save(string root, FeaturesFile f) {
        ChanFiles.WriteJson(PathFor(root), Normalize(f));
    }
    internal static void SaveDraft(string root, FeaturesFile f) {
        // 第一次保存草稿前留下已应用快照，避免应用失败后把草稿误认为当前状态。
        if (!File.Exists(AppliedPathFor(root))) SaveApplied(root, Load(root));
        Save(root, f);
    }
    internal static void SaveApplied(string root, FeaturesFile f) {
        ChanFiles.WriteJson(AppliedPathFor(root), Normalize(f));
    }
}

// v1.4 Beta 5：官方启动器里每个游戏的默认（第一份）游戏包体路径。
// auto 模式沿用启动器记录自动检测；pinned 模式每次应用都强制使用指定目录。
sealed class PathsFile {
    public int schema { get; set; }
    public bool wwPinned { get; set; }
    public string wwDir { get; set; }
    public bool pgrPinned { get; set; }
    public string pgrDir { get; set; }
}

static class PathsStore {
    internal static string PathFor(string root) { return Path.Combine(root, "KuroBiliBackup", "paths.json"); }
    internal static PathsFile Load(string root) {
        PathsFile f = null;
        try { if (File.Exists(PathFor(root))) f = ChanFiles.ReadJson<PathsFile>(PathFor(root)); } catch { f = null; }
        if (f == null) f = new PathsFile();
        f.schema = 1;
        f.wwDir = String.IsNullOrWhiteSpace(f.wwDir) ? null : f.wwDir.Trim();
        f.pgrDir = String.IsNullOrWhiteSpace(f.pgrDir) ? null : f.pgrDir.Trim();
        if (String.IsNullOrEmpty(f.wwDir)) f.wwPinned = false;
        if (String.IsNullOrEmpty(f.pgrDir)) f.pgrPinned = false;
        return f;
    }
    internal static void Save(string root, PathsFile f) {
        if (f == null) f = new PathsFile();
        f.schema = 1;
        f.wwDir = String.IsNullOrWhiteSpace(f.wwDir) ? null : f.wwDir.Trim();
        f.pgrDir = String.IsNullOrWhiteSpace(f.pgrDir) ? null : f.pgrDir.Trim();
        if (String.IsNullOrEmpty(f.wwDir)) f.wwPinned = false;
        if (String.IsNullOrEmpty(f.pgrDir)) f.pgrPinned = false;
        ChanFiles.WriteJson(PathFor(root), f);
    }
}

// 管理页面“添加/移除其他客户端”使用的持久化列表（保存在启动器目录 KuroBiliBackup\extras.json）
static class ExtrasStore {
    internal static string PathFor(string root) { return Path.Combine(root, "KuroBiliBackup", "extras.json"); }
    internal static ExtrasFile Load(string root) {
        ExtrasFile f = null;
        try { if (File.Exists(PathFor(root))) f = ChanFiles.ReadJson<ExtrasFile>(PathFor(root)); } catch { f = null; }
        if (f == null) f = new ExtrasFile();
        f.schema = 1;
        if (f.items == null) f.items = new List<ExtraItem>();
        if (f.nextUid < 1) f.nextUid = 1 + f.items.Select(x => x.uid).DefaultIfEmpty(0).Max();
        return f;
    }
    internal static void Save(string root, ExtrasFile f) { ChanFiles.WriteJson(PathFor(root), f); }
    static bool Overlaps(string a, string b) {
        try {
            string fa = Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar);
            string fb = Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar);
            return String.Equals(fa, fb, StringComparison.OrdinalIgnoreCase)
                || fa.StartsWith(fb + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || fb.StartsWith(fa + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        } catch { return false; }
    }
    static bool SameDir(string a, string b) {
        try { return String.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }
    internal static ExtraItem Add(string root, string game, string channel, string dir, out string error) {
        var file = Load(root);
        var item = AddTo(file, root, game, channel, dir, out error);
        if (item != null) Save(root, file);
        return item;
    }
    // 只把新条目加入内存中的列表（用于“待添加”队列，点应用时再统一保存）
    internal static ExtraItem AddTo(ExtrasFile file, string root, string game, string channel, string dir, out string error) {
        error = null;
        if (game != "ww" && game != "pgr") { error = "未知游戏类型。"; return null; }
        if (channel != ChanFiles.Off && channel != ChanFiles.Bili) { error = "未知渠道类型。"; return null; }
        string full;
        try {
            if (String.IsNullOrWhiteSpace(dir) || dir.IndexOfAny(new[] { '"', '\n', '\r' }) >= 0) throw new ArgumentException();
            full = Path.GetFullPath(dir.TrimEnd('\\'));
        } catch { error = "所选目录无效。"; return null; }
        if (full.Length <= 3 || Path.GetPathRoot(full).TrimEnd('\\').Length + 1 >= full.Length) { error = "不能选择磁盘根目录，请选择游戏目录或空文件夹。"; return null; }
        string rootFull = Path.GetFullPath(root).TrimEnd('\\');
        foreach (var reserved in new[] { Path.Combine(rootFull, "kr_game_cache"), Path.Combine(rootFull, "KuroBiliBackup") }) {
            if (Overlaps(full, reserved)) { error = "不能选择启动器内部目录。"; return null; }
        }
        string exe = game == "ww" ? "Wuthering Waves.exe" : "PGR.exe";
        if (Directory.Exists(full)) {
            bool hasCfg = File.Exists(Path.Combine(full, "launcherDownloadConfig.json"));
            bool hasExe = File.Exists(Path.Combine(full, exe));
            if (hasCfg && !hasExe) { error = "所选目录中的游戏客户端与所选游戏不符（缺少 " + exe + "）。"; return null; }
            if (!hasCfg) {
                bool nonEmpty = false; try { nonEmpty = Directory.EnumerateFileSystemEntries(full).Any(); } catch { nonEmpty = true; }
                if (nonEmpty) { error = "所选文件夹已有其他文件。请选择完整的游戏客户端目录（含 " + exe + " 和 launcherDownloadConfig.json），或选择一个空文件夹用于以后下载。"; return null; }
            }
        }
        var planFile = Path.Combine(rootFull, "KuroBiliBackup", "channels", "plan.json");
        if (File.Exists(planFile)) {
            try {
                var plan = ChanFiles.ReadJson<ChannelPlan>(planFile);
                if (plan != null && plan.games != null) foreach (var kv in plan.games) {
                    if (kv.Value != null && !String.IsNullOrEmpty(kv.Value.dir) && Overlaps(full, kv.Value.dir)) { error = "该目录与默认共享游戏目录重叠，请选择另一个目录。"; return null; }
                }
            } catch { }
        }
        // 同一游戏、同一目录允许各添加一次官服与 B 服（组成共享目录的一对入口，像默认四个入口那样自动切服）；
        // 同一目录同一渠道只能添加一次，且不同游戏的客户端不能共用目录。
        var sameDir = file.items.Where(it => SameDir(it.dir, full)).ToList();
        if (sameDir.Any(it => it.game != game)) { error = "该目录已被其他游戏的客户端使用，不同游戏不能共用同一目录。"; return null; }
        if (sameDir.Any(it => it.channel == channel)) {
            error = "该目录已经添加过同渠道的额外客户端（" + (channel == ChanFiles.Off ? "官服" : "B 服") + "）。同一目录可以再添加另一个渠道，组成官服 / B 服切换的一对入口。"; return null;
        }
        foreach (var it in file.items) {
            if (SameDir(it.dir, full)) continue;
            if (Overlaps(full, it.dir)) { error = "该目录与另一个额外客户端目录相同或相互包含，请选择独立的游戏目录。"; return null; }
        }
        int n = 0;
        if (sameDir.Count > 0) {
            // 与同目录的另一渠道配成一对，沿用同一个编号（例如 官服·2 + B服·2）
            foreach (var it in sameDir) {
                var m = System.Text.RegularExpressions.Regex.Match(it.identity ?? "", "(\\d+)$");
                int v; if (m.Success && int.TryParse(m.Groups[1].Value, out v)) n = Math.Max(n, v);
            }
        }
        if (n < 2) {
            n = 2;
            foreach (var it in file.items) {
                if (it.game != game) continue;
                var m = System.Text.RegularExpressions.Regex.Match(it.identity ?? "", "(\\d+)$");
                int v; if (m.Success && int.TryParse(m.Groups[1].Value, out v)) n = Math.Max(n, v + 1);
            }
        }
        string identity, gid, title, chLabel;
        if (game == "ww") {
            title = "鸣潮";
            if (channel == ChanFiles.Off) { identity = "AkiExtra" + n; gid = "G152E" + n; chLabel = "官服"; }
            else { identity = "AkiBiliExtra" + n; gid = "G152BE" + n; chLabel = "B服"; }
        } else {
            title = "战双帕弥什";
            if (channel == ChanFiles.Off) { identity = "HaruExtra" + n; gid = "G148E" + n; chLabel = "官服"; }
            else { identity = "HaruBiliExtra" + n; gid = "G148BE" + n; chLabel = "B服"; }
        }
        int uid = file.nextUid;
        while (file.items.Any(x => x.uid == uid)) uid++;
        var item = new ExtraItem {
            uid = uid, game = game, channel = channel, dir = full,
            identity = identity, gameId = gid, resId = (20000 + uid).ToString(CultureInfo.InvariantCulture),
            name = title + "（" + chLabel + "·" + n + "）"
        };
        file.items.Add(item);
        file.nextUid = uid + 1;
        return item;
    }
    internal static bool Remove(string root, int uid) {
        var file = Load(root);
        int removed = file.items.RemoveAll(x => x.uid == uid);
        if (removed > 0) Save(root, file);
        return removed > 0;
    }
}

sealed class ChannelVariant {
    public string version { get; set; }
    public Dictionary<string, FileMeta> files { get; set; }
}

sealed class GameState {
    public string title { get; set; }
    public string exe { get; set; }
    public string dir { get; set; }
    public string store { get; set; }
    public string packFile { get; set; }
    public string baseGame { get; set; }
    public List<string> processNames { get; set; }
    public Dictionary<string, List<string>> identities { get; set; }
    public Dictionary<string, List<string>> gameIds { get; set; }
    public Dictionary<string, string> configUrl { get; set; }
    public Dictionary<string, string> backupUrl { get; set; }
    public List<string> legacyDirs { get; set; }
    public List<string> paths { get; set; }
    public string classifiedVersion { get; set; }
    public long nextRefreshTicks { get; set; }
    public Dictionary<string, string> remoteVersion { get; set; }
    public Dictionary<string, ChannelVariant> channels { get; set; }
    public string applied { get; set; }
}

sealed class ChannelConfig {
    public int schema { get; set; }
    public string launcherRoot { get; set; }
    public string statePath { get; set; }
    public string guardExe { get; set; }
    public Dictionary<string, GameState> games { get; set; }
}

sealed class RemotePack {
    public string Name, Version, IndexFile, IndexMd5, BaseUrl;
}
sealed class RemoteIndex {
    public string Version;
    public List<string> Cdns = new List<string>();
    public Dictionary<string, RemotePack> Packs = new Dictionary<string, RemotePack>(StringComparer.OrdinalIgnoreCase);
}
sealed class ManifestEntry {
    public FileMeta Meta;
    public string Pack;
}
sealed class RemoteChannelData {
    public RemoteIndex Index;
    public Dictionary<string, ManifestEntry> Entries = new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
}

static class ChanFiles {
    internal const string Off = "official";
    internal const string Bili = "bilibili";
    internal static readonly string[] Channels = { Off, Bili };
    internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    internal static readonly Regex EntryRx = new Regex("\\{\\s*\"dest\"\\s*:\\s*\"([^\"]+)\"\\s*,\\s*\"md5\"\\s*:\\s*\"([0-9a-fA-F]{32})\"\\s*,\\s*\"size\"\\s*:\\s*(\\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    internal static readonly Regex DestRx = new Regex("\"dest\"\\s*:", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static JavaScriptSerializer Ser() {
        return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
    }
    internal static T ReadJson<T>(string path) where T : class {
        return Ser().Deserialize<T>(File.ReadAllText(path, Encoding.UTF8));
    }
    internal static void WriteJson<T>(string path, T obj) {
        AtomicWrite(path, Utf8.GetBytes(Ser().Serialize(obj)));
    }
    internal static Dictionary<string, object> ReadMap(string path) {
        return Ser().DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
    }
    internal static Dictionary<string, object> Map(object o) { return o as Dictionary<string, object>; }
    internal static string S(Dictionary<string, object> d, string key) {
        object v;
        return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
    }
    internal static Dictionary<string, object> ReadObf(string path) {
        byte[] data = Convert.FromBase64String(File.ReadAllText(path, Encoding.ASCII).Trim());
        for (int i = 0; i < data.Length; i++) data[i] ^= 99;
        return Ser().DeserializeObject(Encoding.UTF8.GetString(data).TrimStart('\ufeff')) as Dictionary<string, object>;
    }

    internal static void AtomicWrite(string path, byte[] data) {
        string dir = Path.GetDirectoryName(path);
        Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllBytes(tmp, data);
            if (File.Exists(path)) {
                try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
                try { File.Replace(tmp, path, null, true); return; } catch { }
                File.Delete(path);
            }
            File.Move(tmp, path);
        } finally {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    // ---------------- 文件工具 ----------------
    internal static string Md5Bytes(byte[] data) {
        using (var h = MD5.Create()) return BitConverter.ToString(h.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }
    internal static string Md5File(string path) {
        using (var h = MD5.Create())
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 131072)) {
            return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }
    }
    internal static long VersionKey(string v) {
        if (String.IsNullOrEmpty(v)) return 0;
        var parts = v.Split('.');
        long key = 0;
        foreach (var p in parts) {
            long n;
            if (!long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out n)) return 0;
            key = key * 1000 + Math.Min(n, 999);
        }
        return key;
    }
    internal static string SafeRel(string rel) {
        if (rel == null) throw new InvalidDataException("空的资源路径");
        string r = rel.Replace('\\', '/').TrimStart('/');
        if (r.Length == 0 || r.IndexOf(':') >= 0 || r.IndexOf('\0') >= 0) throw new InvalidDataException("资源路径异常：" + rel);
        foreach (var seg in r.Split('/')) {
            if (seg.Length == 0 || seg == "." || seg == "..") throw new InvalidDataException("资源路径异常：" + rel);
        }
        return r;
    }
    internal static string Under(string baseDir, string rel) {
        string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(baseDir, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("路径越界：" + rel);
        return full;
    }
    internal static string RelOf(string baseDir, string full) {
        string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string f = Path.GetFullPath(full);
        if (!f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        return f.Substring(root.Length).Replace('\\', '/');
    }
    internal static void DeleteFileSafe(string path) {
        if (!File.Exists(path)) return;
        try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
        File.Delete(path);
    }
    internal static void PruneEmptyDirs(string dir, string stopDir) {
        try {
            string stop = Path.GetFullPath(stopDir).TrimEnd(Path.DirectorySeparatorChar);
            string cur = Path.GetFullPath(dir);
            while (cur.Length > stop.Length && cur.StartsWith(stop + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) {
                if (!Directory.Exists(cur) || Directory.EnumerateFileSystemEntries(cur).Any()) break;
                Directory.Delete(cur);
                cur = Path.GetDirectoryName(cur);
            }
        } catch { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, int dwFlags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION info);
    [StructLayout(LayoutKind.Sequential)]
    struct BY_HANDLE_FILE_INFORMATION {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
    internal static bool SameFile(string a, string b) {
        try {
            if (!File.Exists(a) || !File.Exists(b)) return false;
            using (var ha = CreateFileW(a, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
            using (var hb = CreateFileW(b, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero)) {
                if (ha.IsInvalid || hb.IsInvalid) return false;
                BY_HANDLE_FILE_INFORMATION ia, ib;
                if (!GetFileInformationByHandle(ha, out ia) || !GetFileInformationByHandle(hb, out ib)) return false;
                return ia.VolumeSerialNumber == ib.VolumeSerialNumber && ia.FileIndexHigh == ib.FileIndexHigh && ia.FileIndexLow == ib.FileIndexLow;
            }
        } catch { return false; }
    }
    // 用硬链接替换 dest 指向 source 的内容；文件系统不支持硬链接时退回复制。
    internal static bool LinkReplace(string dest, string source) {
        if (SameFile(dest, source)) return true;
        string dir = Path.GetDirectoryName(dest);
        Directory.CreateDirectory(dir);
        string tmp = dest + ".ktlink." + Guid.NewGuid().ToString("N") + ".tmp";
        Exception last = null;
        for (int attempt = 0; attempt < 5; attempt++) {
            try {
                if (File.Exists(dest)) { try { File.SetAttributes(dest, FileAttributes.Normal); } catch { } }
                bool linked = false;
                try { linked = CreateHardLinkW(tmp, source, IntPtr.Zero); } catch { linked = false; }
                if (!linked) File.Copy(source, tmp, true);
                if (MoveFileExW(tmp, dest, 0x1 | 0x8)) return linked;
                int err = Marshal.GetLastWin32Error();
                if (File.Exists(dest)) File.Delete(dest);
                if (MoveFileExW(tmp, dest, 0x8)) return linked;
                if (!File.Exists(tmp) && File.Exists(dest)) return linked;
                last = new IOException("无法写入文件（" + err + "）：" + dest);
            } catch (Exception e) {
                last = e;
            } finally {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
            Thread.Sleep(80 * (attempt + 1));
        }
        throw last ?? new IOException("无法写入文件：" + dest);
    }

    // ---------------- 网络与清单 ----------------
    internal static void InitTls() {
        try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        try { ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 8); } catch { }
    }
    internal static byte[] GunzipIfNeeded(byte[] data) {
        if (data.Length >= 2 && data[0] == 0x1f && data[1] == 0x8b) {
            using (var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress))
            using (var ms = new MemoryStream()) {
                byte[] buf = new byte[131072]; int n;
                while ((n = gz.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                return ms.ToArray();
            }
        }
        return data;
    }
    internal static byte[] HttpGetBytes(string url, int timeoutMs, CancellationToken ct) {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = AppInfo.UserAgent;
        req.Timeout = timeoutMs; req.ReadWriteTimeout = timeoutMs; req.AllowAutoRedirect = true;
        using (ct.Register(req.Abort))
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var s = resp.GetResponseStream())
        using (var ms = new MemoryStream()) {
            byte[] buf = new byte[131072]; int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); ms.Write(buf, 0, n); }
            return ms.ToArray();
        }
    }
    internal static RemoteIndex ParseIndex(byte[] raw) {
        var obj = Map(Ser().DeserializeObject(Encoding.UTF8.GetString(raw).TrimStart('\ufeff')));
        if (obj == null) throw new InvalidDataException("渠道清单为空");
        var idx = new RemoteIndex();
        var cdns = obj.ContainsKey("cdnList") ? obj["cdnList"] as object[] : null;
        if (cdns != null) {
            foreach (var c in cdns) {
                var u = S(Map(c), "url");
                if (!String.IsNullOrEmpty(u)) idx.Cdns.Add(u.TrimEnd('/'));
            }
        }
        var packs = Map(obj.ContainsKey("resourcePacks") ? obj["resourcePacks"] : null);
        if (packs == null || packs.Count == 0) throw new InvalidDataException("渠道清单缺少资源包");
        foreach (var kv in packs) {
            var pd = Map(kv.Value); if (pd == null) continue;
            var p = new RemotePack {
                Name = kv.Key, Version = S(pd, "version"), IndexFile = S(pd, "indexFile"),
                IndexMd5 = S(pd, "indexFileMd5"), BaseUrl = S(pd, "baseUrl") ?? ""
            };
            if (String.IsNullOrEmpty(p.IndexFile)) continue;
            idx.Packs[kv.Key] = p;
        }
        if (idx.Packs.Count == 0 || idx.Cdns.Count == 0) throw new InvalidDataException("渠道清单格式变化");
        RemotePack main;
        if (idx.Packs.TryGetValue("common", out main) || idx.Packs.TryGetValue("default", out main)) idx.Version = main.Version;
        else { main = idx.Packs.Values.First(); idx.Version = main.Version; }
        if (String.IsNullOrEmpty(idx.Version)) throw new InvalidDataException("渠道清单缺少版本号");
        return idx;
    }
    internal static RemoteIndex FetchIndex(GameState g, string ch, CancellationToken ct) {
        var urls = new List<string>();
        string u;
        if (g.configUrl != null && g.configUrl.TryGetValue(ch, out u) && !String.IsNullOrEmpty(u)) urls.Add(u);
        if (g.backupUrl != null && g.backupUrl.TryGetValue(ch, out u) && !String.IsNullOrEmpty(u) && !urls.Contains(u)) urls.Add(u);
        Exception last = null;
        foreach (var url in urls) {
            ct.ThrowIfCancellationRequested();
            try {
                byte[] data = GunzipIfNeeded(HttpGetBytes(url, 20000, ct));
                return ParseIndex(data);
            } catch (OperationCanceledException) { throw; } catch (Exception e) { last = e; }
        }
        throw new IOException("无法获取" + (ch == Off ? "官服" : "B 服") + "资源清单：" + (last != null ? last.Message : "没有可用地址"));
    }
    internal static Dictionary<string, FileMeta> FetchManifest(RemoteIndex idx, RemotePack pack, CancellationToken ct) {
        Exception last = null;
        byte[] raw = null; string text = null; int destCount = -1;
        foreach (var cdn in idx.Cdns) {
            ct.ThrowIfCancellationRequested();
            try {
                string url = cdn + "/" + pack.IndexFile.TrimStart('/');
                byte[] data = GunzipIfNeeded(HttpGetBytes(url, 30000, ct));
                if (!String.IsNullOrEmpty(pack.IndexMd5) && !Md5Bytes(data).Equals(pack.IndexMd5, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("资源清单校验失败");
                text = Encoding.UTF8.GetString(data).TrimStart('\ufeff');
                raw = data; break;
            } catch (OperationCanceledException) { throw; } catch (Exception e) { last = e; }
        }
        if (text == null) throw new IOException("无法获取资源清单 " + pack.Name + "：" + (last != null ? last.Message : ""));
        var result = new Dictionary<string, FileMeta>(StringComparer.Ordinal);
        int matches = 0;
        foreach (Match m in EntryRx.Matches(text)) {
            matches++;
            string dest = SafeRel(m.Groups[1].Value);
            long size; if (!long.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out size)) throw new InvalidDataException("资源清单大小异常");
            if (!result.ContainsKey(dest)) result[dest] = new FileMeta { md5 = m.Groups[2].Value.ToLowerInvariant(), size = size };
        }
        destCount = DestRx.Matches(text).Count;
        if (destCount == 0 || matches != destCount) throw new InvalidDataException("资源清单格式变化（" + pack.Name + "）");
        return result;
    }
    internal static RemoteChannelData FetchChannelData(GameState g, string ch, CancellationToken ct) {
        var idx = FetchIndex(g, ch, ct);
        var data = new RemoteChannelData { Index = idx };
        foreach (var pack in idx.Packs.Values) {
            ct.ThrowIfCancellationRequested();
            var entries = FetchManifest(idx, pack, ct);
            foreach (var kv in entries) if (!data.Entries.ContainsKey(kv.Key)) data.Entries[kv.Key] = new ManifestEntry { Meta = kv.Value, Pack = pack.Name };
        }
        return data;
    }
    internal static string BuildFileUrl(RemoteIndex idx, string packName, string dest) {
        RemotePack pack; if (!idx.Packs.TryGetValue(packName, out pack)) pack = idx.Packs.Values.First();
        string baseUrl = (pack.BaseUrl ?? "").Trim('/');
        string path = String.Join("/", dest.Split('/').Select(Uri.EscapeDataString));
        return idx.Cdns[0] + "/" + (baseUrl.Length > 0 ? baseUrl + "/" : "") + path;
    }
    internal static void DownloadFile(RemoteIndex idx, string packName, string dest, FileMeta meta, string finalPath, Action<long> onBytes, CancellationToken ct) {
        RemotePack pack; if (!idx.Packs.TryGetValue(packName, out pack)) pack = idx.Packs.Values.First();
        string baseUrl = (pack.BaseUrl ?? "").Trim('/');
        string path = String.Join("/", dest.Split('/').Select(Uri.EscapeDataString));
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath));
        string part = finalPath + ".ktpart";
        Exception last = null;
        foreach (var cdn in idx.Cdns) {
            ct.ThrowIfCancellationRequested();
            try {
                long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (have > meta.size) { File.Delete(part); have = 0; }
                if (have == meta.size) {
                    if (Md5File(part).Equals(meta.md5, StringComparison.OrdinalIgnoreCase)) { if (File.Exists(finalPath)) File.Delete(finalPath); File.Move(part, finalPath); return; }
                    File.Delete(part); have = 0;
                }
                string url = cdn + "/" + (baseUrl.Length > 0 ? baseUrl + "/" : "") + path;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = AppInfo.UserAgent;
                req.Timeout = 30000; req.ReadWriteTimeout = 60000; req.AllowAutoRedirect = true;
                if (have > 0) req.AddRange(have);
                using (ct.Register(req.Abort))
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream()) {
                    bool append = have > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                    using (var fs = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None)) {
                        if (!append) have = 0;
                        byte[] buf = new byte[131072]; int n; long since = 0;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) {
                            ct.ThrowIfCancellationRequested();
                            fs.Write(buf, 0, n); have += n; since += n;
                            if (since >= 262144) { since = 0; if (onBytes != null) onBytes(262144); }
                        }
                        if (since > 0 && onBytes != null) onBytes(since);
                    }
                }
                long len = new FileInfo(part).Length;
                if (len != meta.size) throw new IOException("下载不完整（" + len + "/" + meta.size + "）");
                if (!Md5File(part).Equals(meta.md5, StringComparison.OrdinalIgnoreCase)) { File.Delete(part); throw new IOException("文件校验失败"); }
                if (File.Exists(finalPath)) File.Delete(finalPath);
                File.Move(part, finalPath);
                return;
            } catch (OperationCanceledException) { throw; } catch (Exception e) { last = e; }
        }
        throw new IOException("下载失败：" + dest + "（" + (last != null ? last.Message : "未知错误") + "）");
    }

    internal static List<string> LoadBaseline(string gameKey) {
        try {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("baseline.json")) {
                if (s == null) return new List<string>();
                using (var r = new StreamReader(s, Encoding.UTF8)) {
                    var obj = Map(Ser().DeserializeObject(r.ReadToEnd()));
                    var games = Map(obj != null && obj.ContainsKey("games") ? obj["games"] : null);
                    var g = Map(games != null && games.ContainsKey(gameKey) ? games[gameKey] : null);
                    var arr = g != null && g.ContainsKey("paths") ? g["paths"] as object[] : null;
                    var list = new List<string>();
                    if (arr != null) foreach (var o in arr) { var p = Convert.ToString(o); if (!String.IsNullOrEmpty(p)) list.Add(SafeRel(p)); }
                    return list;
                }
            }
        } catch { return new List<string>(); }
    }
}

// ---------------------------------------------------------------------------
// 运行时：识别渠道、同步组件仓库、切换游戏目录中的渠道文件
// ---------------------------------------------------------------------------
sealed class ChannelRuntime {
    internal ChannelConfig cfg;
    internal string configPath;

    internal ChannelRuntime(ChannelConfig config, string path) { cfg = config; configPath = path; }

    internal void Save() { lock (cfg) ChanFiles.WriteJson(configPath, cfg); }

    internal static string StorePath(GameState g, string ch, string rel) {
        return ChanFiles.Under(Path.Combine(g.store, ch), rel);
    }
    internal static FileMeta Meta(GameState g, string ch, string rel) {
        if (g == null || g.channels == null) return null;
        ChannelVariant v;
        if (!g.channels.TryGetValue(ch, out v) || v == null || v.files == null) return null;
        FileMeta m; return v.files.TryGetValue(rel, out m) ? m : null;
    }

    internal static string InstalledVersion(GameState g) {
        try {
            if (g == null || String.IsNullOrEmpty(g.dir) || String.IsNullOrEmpty(g.exe)) return null;
            if (!File.Exists(Path.Combine(g.dir, g.exe))) return null;
            string cfgFile = Path.Combine(g.dir, "launcherDownloadConfig.json");
            if (!File.Exists(cfgFile)) return null;
            var o = ChanFiles.ReadMap(cfgFile);
            if (o == null || !String.IsNullOrEmpty(ChanFiles.S(o, "state"))) return null;
            var bundles = ChanFiles.Map(o.ContainsKey("bundles") ? o["bundles"] : null);
            var vers = new List<string>();
            if (bundles != null) {
                foreach (var kv in bundles) {
                    var b = ChanFiles.Map(kv.Value); if (b == null) continue;
                    string ver = ChanFiles.S(b, "version"), st = ChanFiles.S(b, "state");
                    if (!String.IsNullOrEmpty(ver) && String.IsNullOrEmpty(st)) vers.Add(ver);
                }
            }
            if (vers.Count == 0) {
                string top = ChanFiles.S(o, "version");
                if (!String.IsNullOrEmpty(top)) vers.Add(top);
            }
            string packVer = null;
            string pf = Path.Combine(g.dir, "launcherDownloadConfig", String.IsNullOrEmpty(g.packFile) ? "" : g.packFile);
            if (File.Exists(pf)) { try { packVer = ChanFiles.S(ChanFiles.ReadMap(pf), "version"); } catch { } }
            if (vers.Count == 0 && String.IsNullOrEmpty(packVer)) return null;
            string best = vers.OrderByDescending(ChanFiles.VersionKey).FirstOrDefault();
            if (!String.IsNullOrEmpty(packVer) && (vers.Count == 0 || vers.Contains(packVer))) return packVer;
            return !String.IsNullOrEmpty(best) ? best : packVer;
        } catch { return null; }
    }

    internal static bool GameRunning(GameState g) {
        if (g == null || g.processNames == null) return false;
        foreach (var name in g.processNames) {
            if (String.IsNullOrEmpty(name)) continue;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) {
                using (p) {
                    try {
                        if (p.HasExited) continue;
                        string path = ProcessUtil.FullPath(p);
                        // 路径不可读时保持保守阻塞；可读时必须属于当前共享游戏目录。
                        if (path == null || ProcessUtil.Under(g.dir, path)) return true;
                    } catch { return true; }
                }
            }
        }
        return false;
    }

    internal static bool StoreSizesMatch(GameState g, string ch, Dictionary<string, FileMeta> files, bool verifyMd5) {
        if (g == null || files == null) return false;
        try {
            foreach (var kv in files) {
                if (kv.Value == null) continue;
                string sf = StorePath(g, ch, kv.Key);
                var fi = new FileInfo(sf);
                if (!fi.Exists || fi.Length != kv.Value.size) return false;
                if (verifyMd5 && !ChanFiles.Md5File(sf).Equals(kv.Value.md5, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        } catch { return false; }
    }

    // 把游戏目录中属于当前渠道、且内容与清单一致的文件收进仓库（启动器更新写入的新文件）。
    // 若游戏目录中的文件与清单不符（例如上次切换被中断留下的残留），不覆盖仓库内容。
    internal static void Absorb(GameState g, string ch) {
        ChannelVariant v;
        if (g == null || g.channels == null || !g.channels.TryGetValue(ch, out v) || v == null || v.files == null) return;
        foreach (var kv in v.files) {
            if (kv.Value == null) continue;
            string gf = ChanFiles.Under(g.dir, kv.Key);
            if (!File.Exists(gf)) continue;
            string sf = StorePath(g, ch, kv.Key);
            if (ChanFiles.SameFile(sf, gf)) continue;
            var fi = new FileInfo(gf);
            if (fi.Length != kv.Value.size) continue;
            try { if (!ChanFiles.Md5File(gf).Equals(kv.Value.md5, StringComparison.OrdinalIgnoreCase)) continue; } catch { continue; }
            ChanFiles.LinkReplace(sf, gf);
        }
    }

    internal static void Apply(GameState g, string ch) {
        ChannelVariant v;
        if (g == null || g.channels == null || !g.channels.TryGetValue(ch, out v) || v == null || v.files == null)
            throw new InvalidDataException("缺少 " + (ch == ChanFiles.Off ? "官服" : "B 服") + " 组件信息，请重新运行双服助手。");
        var paths = g.paths ?? new List<string>();
        var deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try {
            foreach (var rel in paths) {
                FileMeta m;
                bool has = v.files.TryGetValue(rel, out m) && m != null;
                string gf = ChanFiles.Under(g.dir, rel);
                if (has) {
                    string sf = StorePath(g, ch, rel);
                    var sfInfo = new FileInfo(sf);
                    if (!sfInfo.Exists) throw new InvalidDataException("登录组件不完整：" + rel);
                    if (sfInfo.Length != m.size) throw new InvalidDataException("登录组件大小不符：" + rel);
                    if (!ChanFiles.SameFile(gf, sf)) ChanFiles.LinkReplace(gf, sf);
                } else {
                    if (File.Exists(gf)) ChanFiles.DeleteFileSafe(gf);
                    string parent = Path.GetDirectoryName(gf);
                    if (Directory.Exists(parent)) deleted.Add(parent);
                }
            }
        } finally {
            foreach (var dir in deleted) ChanFiles.PruneEmptyDirs(dir, g.dir);
        }
        g.applied = ch;
    }

    internal static string DetectSourceChannel(GameState g) {
        double so = 0, sb = 0;
        var paths = g.paths ?? new List<string>();
        foreach (var rel in paths) {
            string gf = ChanFiles.Under(g.dir, rel);
            bool exists = File.Exists(gf);
            long len = exists ? new FileInfo(gf).Length : 0;
            foreach (var ch in ChanFiles.Channels) {
                var m = Meta(g, ch, rel);
                bool expected = m != null;
                double sc = 0;
                if (exists != expected) sc -= 2;
                else if (expected) {
                    if (len != m.size) sc -= 2;
                    else if (m.size <= 2L * 1024 * 1024) {
                        if (ChanFiles.Md5File(gf).Equals(m.md5, StringComparison.OrdinalIgnoreCase)) sc += 2; else sc -= 2;
                    } else sc += 2;
                }
                if (ch == ChanFiles.Off) so += sc; else sb += sc;
            }
        }
        if (Math.Abs(so - sb) > 0.01) return so > sb ? ChanFiles.Off : ChanFiles.Bili;
        // 平局时看 launcherDownloadConfig.json 的 appId
        try {
            var o = ChanFiles.ReadMap(Path.Combine(g.dir, "launcherDownloadConfig.json"));
            string app = ChanFiles.S(o, "appId");
            if (app == "10004" || app == "10011") return ChanFiles.Bili;
        } catch { }
        return ChanFiles.Off;
    }

    // 重新对比官服与 B 服清单，得到渠道差异文件集合及各渠道的期望清单
    internal void RefreshClassification(GameState g, string installedVer, Action<string, long, long> progress, CancellationToken ct) {
        if (progress != null) progress("正在核对官服与 B 服的文件差异…", 0, 0);
        var off = ChanFiles.FetchChannelData(g, ChanFiles.Off, ct);
        ct.ThrowIfCancellationRequested();
        var bili = ChanFiles.FetchChannelData(g, ChanFiles.Bili, ct);
        var gRemote = new Dictionary<string, string> { { ChanFiles.Off, off.Index.Version }, { ChanFiles.Bili, bili.Index.Version } };
        if (g.channels == null) g.channels = new Dictionary<string, ChannelVariant>();
        if (g.remoteVersion == null) g.remoteVersion = new Dictionary<string, string>();
        g.remoteVersion[ChanFiles.Off] = off.Index.Version;
        g.remoteVersion[ChanFiles.Bili] = bili.Index.Version;
        if (String.Equals(off.Index.Version, bili.Index.Version, StringComparison.Ordinal)) {
            var union = new HashSet<string>(off.Entries.Keys, StringComparer.Ordinal);
            union.UnionWith(bili.Entries.Keys);
            var diff = new List<string>();
            foreach (var p in union) {
                ManifestEntry a, b; bool ha = off.Entries.TryGetValue(p, out a), hb = bili.Entries.TryGetValue(p, out b);
                if (ha != hb || (ha && (a.Meta.size != b.Meta.size || !String.Equals(a.Meta.md5, b.Meta.md5, StringComparison.OrdinalIgnoreCase)))) diff.Add(p);
            }
            if (diff.Count == 0) throw new InvalidDataException("未发现官服与 B 服的差异文件，清单格式可能已变化。");
            foreach (var p in diff) {
                if (p.IndexOf("launcherDownloadConfig", StringComparison.OrdinalIgnoreCase) >= 0 || p.IndexOf("launcherDownloadConfig.json", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new InvalidDataException("渠道差异超出预期范围，已停止。");
            }
            diff.Sort(StringComparer.Ordinal);
            g.paths = diff;
            g.channels[ChanFiles.Off] = new ChannelVariant {
                version = null,
                files = diff.Where(off.Entries.ContainsKey).ToDictionary(p => p, p => off.Entries[p].Meta, StringComparer.Ordinal)
            };
            g.channels[ChanFiles.Bili] = new ChannelVariant {
                version = null,
                files = diff.Where(bili.Entries.ContainsKey).ToDictionary(p => p, p => bili.Entries[p].Meta, StringComparer.Ordinal)
            };
            g.classifiedVersion = installedVer;
            g.nextRefreshTicks = 0;
        } else {
            // 两个渠道版本暂时不同：不直接对比（公共文件差异会混进来），沿用已知差异路径
            if (g.paths == null || g.paths.Count == 0) g.paths = ChanFiles.LoadBaseline(!String.IsNullOrEmpty(g.baseGame) ? g.baseGame : FindGameKey(g));
            var keep = new HashSet<string>(g.paths, StringComparer.Ordinal);
            g.channels[ChanFiles.Off] = new ChannelVariant {
                version = null,
                files = off.Entries.Where(kv => keep.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value.Meta, StringComparer.Ordinal)
            };
            g.channels[ChanFiles.Bili] = new ChannelVariant {
                version = null,
                files = bili.Entries.Where(kv => keep.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value.Meta, StringComparer.Ordinal)
            };
            g.classifiedVersion = "partial:" + installedVer;
            g.nextRefreshTicks = DateTime.UtcNow.AddMinutes(3).Ticks;
        }
        g.classifiedVersion = String.Equals(off.Index.Version, bili.Index.Version, StringComparison.Ordinal) ? installedVer : g.classifiedVersion;
    }
    string FindGameKey(GameState g) {
        foreach (var kv in cfg.games) if (Object.ReferenceEquals(kv.Value, g)) return kv.Key;
        return "";
    }

    // 将某一渠道的差异文件同步进组件仓库（必要时从 CDN 下载）
    internal void SyncChannel(GameState g, string ch, Action<string, long, long> progress, CancellationToken ct) {
        if (g.channels == null) g.channels = new Dictionary<string, ChannelVariant>();
        ChannelVariant variant;
        g.channels.TryGetValue(ch, out variant);
        string installedVer = InstalledVersion(g);
        if (variant != null && variant.version != null && variant.version == installedVer && StoreSizesMatch(g, ch, variant.files, false)) return;
        var idx = ChanFiles.FetchIndex(g, ch, ct);
        string remoteVer = idx.Version;
        if (variant != null && variant.version == remoteVer && StoreSizesMatch(g, ch, variant.files, false)) return;
        // 需要读取完整清单来确认每个差异文件
        var all = new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
        foreach (var pack in idx.Packs.Values) {
            ct.ThrowIfCancellationRequested();
            var entries = ChanFiles.FetchManifest(idx, pack, ct);
            foreach (var kv in entries) if (!all.ContainsKey(kv.Key)) all[kv.Key] = new ManifestEntry { Meta = kv.Value, Pack = pack.Name };
        }
        var expected = new Dictionary<string, FileMeta>(StringComparer.Ordinal);
        var expectedPack = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rel in g.paths ?? new List<string>()) {
            ManifestEntry e;
            if (all.TryGetValue(rel, out e)) { expected[rel] = e.Meta; expectedPack[rel] = e.Pack; }
        }
        var missing = new List<string>();
        long totalNeed = 0;
        foreach (var kv in expected) {
            string sf = StorePath(g, ch, kv.Key);
            var fi = new FileInfo(sf);
            bool ok = fi.Exists && fi.Length == kv.Value.size && ChanFiles.Md5File(sf).Equals(kv.Value.md5, StringComparison.OrdinalIgnoreCase);
            if (!ok) { missing.Add(kv.Key); totalNeed += kv.Value.size; }
        }
        string label = ch == ChanFiles.Bili ? "B 服" : "官服";
        string status = "正在为" + label + "准备登录组件…";
        long done = 0;
        if (progress != null) progress(status, 0, totalNeed);
        foreach (var rel in missing) {
            ct.ThrowIfCancellationRequested();
            string sf = StorePath(g, ch, rel);
            long baseDone = done;
            ChanFiles.DownloadFile(idx, expectedPack[rel], rel, expected[rel], sf, delta => {
                done += delta;
                if (progress != null) progress(status, Math.Min(done, totalNeed), totalNeed);
            }, ct);
            done = baseDone + expected[rel].size;
            if (progress != null) progress(status, Math.Min(done, totalNeed), totalNeed);
        }
        // 清理仓库中已不属于该渠道的旧文件
        string chStore = Path.Combine(g.store, ch);
        if (Directory.Exists(chStore)) {
            foreach (var f in Directory.EnumerateFiles(chStore, "*", SearchOption.AllDirectories).ToList()) {
                string rel = ChanFiles.RelOf(chStore, f);
                if (rel == null) continue;
                if (rel.EndsWith(".ktpart", StringComparison.OrdinalIgnoreCase) || rel.Contains(".ktlink.")) { try { File.Delete(f); } catch { } continue; }
                if (!expected.ContainsKey(rel)) {
                    try { ChanFiles.DeleteFileSafe(f); } catch { }
                    ChanFiles.PruneEmptyDirs(Path.GetDirectoryName(f), chStore);
                }
            }
        }
        g.channels[ch] = new ChannelVariant { version = remoteVer, files = expected };
        if (g.remoteVersion == null) g.remoteVersion = new Dictionary<string, string>();
        g.remoteVersion[ch] = remoteVer;
    }

    internal static bool AppliedMatches(GameState g, string ch) {
        ChannelVariant v;
        if (g == null || g.channels == null || !g.channels.TryGetValue(ch, out v) || v == null || v.files == null) return false;
        try {
            foreach (var rel in g.paths ?? new List<string>()) {
                FileMeta m;
                bool has = v.files.TryGetValue(rel, out m) && m != null;
                string gf = ChanFiles.Under(g.dir, rel);
                if (has) {
                    string sf = StorePath(g, ch, rel);
                    if (!File.Exists(gf) || !ChanFiles.SameFile(gf, sf)) return false;
                } else {
                    if (File.Exists(gf)) return false;
                }
            }
            return true;
        } catch { return false; }
    }

    // 守护进程/助手共用的核心入口：确保游戏目录当前指向 target 渠道
    internal bool EnsureReady(string gameKey, string target, Action<string, long, long> progress, CancellationToken ct) {
        GameState g;
        if (cfg.games == null || !cfg.games.TryGetValue(gameKey, out g) || g == null || String.IsNullOrEmpty(g.dir)) return false;
        string installedVer = InstalledVersion(g);
        if (installedVer == null) return false; // 未安装或仍在下载
        bool partialFresh = g.classifiedVersion == "partial:" + installedVer && DateTime.UtcNow.Ticks < g.nextRefreshTicks;
        if (!partialFresh) {
            bool needClass = g.paths == null || g.paths.Count == 0 || g.classifiedVersion != installedVer;
            if (needClass) RefreshClassification(g, installedVer, progress, ct);
        }
        if (g.paths == null || g.paths.Count == 0) return false;
        if (g.channels == null || !g.channels.ContainsKey(target)) return false;
        if (g.applied == null) {
            string src = DetectSourceChannel(g);
            Absorb(g, src);
            g.applied = src;
            Save();
        }
        if (g.applied == target) {
            Absorb(g, target);
            string rv = null; if (g.remoteVersion != null) g.remoteVersion.TryGetValue(target, out rv);
            if (rv != null && rv != installedVer) { Save(); return true; } // 游戏本体待更新，不追新
            var v = g.channels[target];
            if (v != null && v.files != null && StoreSizesMatch(g, target, v.files, true)) {
                v.version = installedVer;
                if (!AppliedMatches(g, target)) { if (GameRunning(g)) throw new GameBusy(); Apply(g, target); }
                Save(); return true;
            }
            SyncChannel(g, target, progress, ct);
            if (GameRunning(g)) throw new GameBusy();
            Apply(g, target);
            Save();
            return true;
        }
        // 切换前先把当前渠道在游戏目录中的最新文件收进它的仓库（保留启动器更新写入的内容）
        Absorb(g, g.applied);
        SyncChannel(g, target, progress, ct);
        if (GameRunning(g)) throw new GameBusy();
        Apply(g, target);
        Save();
        return true;
    }
}

// ---------------------------------------------------------------------------
// 助手调用的安装/还原流程
// ---------------------------------------------------------------------------
static class ChannelSetup {
    internal const string GuardName = "KuroTwinGuard";
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string BackupDir(string root) { return Path.Combine(root, "KuroBiliBackup"); }
    internal static string ChannelsDir(string root) { return Path.Combine(BackupDir(root), "channels"); }
    internal static string ConfigPath(string root) { return Path.Combine(ChannelsDir(root), "config.json"); }
    internal static string PlanPath(string root) { return Path.Combine(ChannelsDir(root), "plan.json"); }
    internal static string GuardPath(string root) { return Path.Combine(BackupDir(root), GuardName + ".exe"); }

    internal static string RunValueName(string root, bool adaptive) {
        if (!adaptive) return GuardName;
        try {
            string tag = ChanFiles.Md5Bytes(Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd('\\').ToLowerInvariant())).Substring(0, 10);
            return GuardName + "_" + tag;
        } catch { return GuardName + "_adaptive"; }
    }
    internal static int StopGuard() {
        int closed = 0;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(GuardName)) {
            using (p) { try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); closed++; } } catch { } }
        }
        return closed;
    }
    // 只结束属于指定启动器目录的守护，避免配置一个 B 服启动器时误伤另一个 B 服启动器的守护。
    internal static int StopGuardFor(string guardExePath) {
        int closed = 0;
        string target = null;
        try { target = Path.GetFullPath(guardExePath); } catch { return 0; }
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(GuardName)) {
            using (p) {
                try {
                    if (p.HasExited) continue;
                    string path = null; try { path = p.MainModule.FileName; } catch { }
                    if (path == null || !String.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase)) continue;
                    p.Kill(); p.WaitForExit(3000); closed++;
                } catch { }
            }
        }
        return closed;
    }
    internal static void RemoveAutostart(string valueName) {
        try {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (k != null) k.DeleteValue(valueName, false);
        } catch { }
    }
    static void StartGuard(string root) {
        string exe = GuardPath(root);
        try {
            var psi = new System.Diagnostics.ProcessStartInfo(exe, "--guard") { UseShellExecute = false, WorkingDirectory = BackupDir(root), CreateNoWindow = true };
            System.Diagnostics.Process.Start(psi);
        } catch { }
    }
    static void InstallGuard(string root, string valueName) {
        string target = GuardPath(root);
        string current = Assembly.GetExecutingAssembly().Location;
        StopGuardFor(target);
        Directory.CreateDirectory(BackupDir(root));
        if (!String.Equals(Path.GetFullPath(current), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) {
            try { File.Copy(current, target, true); } catch (IOException) { }
        }
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) {
            if (k != null) k.SetValue(valueName, "\"" + target + "\" --guard");
        }
        StartGuard(root);
    }

    static string StoreDirFor(string root, string key, string gameDir) {
        string candidate = Path.Combine(ChannelsDir(root), key);
        try {
            if (String.Equals(Path.GetPathRoot(Path.GetFullPath(candidate)), Path.GetPathRoot(Path.GetFullPath(gameDir)), StringComparison.OrdinalIgnoreCase)) return candidate;
        } catch { }
        string parent = Path.GetDirectoryName(Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar));
        return Path.Combine(parent, "." + Path.GetFileName(Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar)) + ".kurotwin", key);
    }

    internal static ChannelConfig LoadOrNewConfig(string root) {
        string path = ConfigPath(root);
        ChannelConfig cfg = null;
        if (File.Exists(path)) { try { cfg = ChanFiles.ReadJson<ChannelConfig>(path); } catch { cfg = null; } }
        if (cfg == null) cfg = new ChannelConfig();
        cfg.schema = 2;
        cfg.launcherRoot = root;
        cfg.statePath = Path.Combine(root, "kr_game_cache", "platform_ui_state.bin");
        cfg.guardExe = GuardPath(root);
        if (cfg.games == null) cfg.games = new Dictionary<string, GameState>();
        return cfg;
    }

    static void FillGame(GameState g, PlanGame pg, string store) {
        g.title = pg.title; g.exe = pg.exe; g.dir = pg.dir; g.store = store; g.packFile = pg.packFile;
        g.processNames = pg.processNames ?? new List<string>();
        g.identities = pg.identities; g.gameIds = pg.gameIds;
        g.configUrl = pg.configUrl; g.backupUrl = pg.backupUrl;
        g.legacyDirs = pg.legacyDirs ?? new List<string>();
        if (g.channels == null) g.channels = new Dictionary<string, ChannelVariant>();
        if (g.paths == null) g.paths = new List<string>();
        if (g.remoteVersion == null) g.remoteVersion = new Dictionary<string, string>();
    }

    static void ClearDir(string dir) {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    static string NormDir(string dir) {
        try { return Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar); } catch { return dir ?? ""; }
    }

    static bool IsBili(string ch) { return String.Equals(ch, ChanFiles.Bili, StringComparison.OrdinalIgnoreCase); }
    static string ChannelLabel(string ch) { return IsBili(ch) ? "B 服" : "官服"; }

    // 关闭共享包体入口时，把对应目录切回目标渠道（官方入口默认切回官服；单游戏 B 服启动器还原时切回 B 服）。
    // 切换失败会保留组件仓库和状态，由守护或下次应用 / 还原继续完成，避免在目录里留下错误渠道却删掉仓库。
    static bool RevertToChannel(GameState g, string target, ChannelRuntime rt, Action<string, long, long> progress, CancellationToken ct, List<string> notes, string label) {
        if (g == null || String.IsNullOrEmpty(g.dir)) return true;
        target = IsBili(target) ? ChanFiles.Bili : ChanFiles.Off;
        try {
            string installed = ChannelRuntime.InstalledVersion(g);
            if (installed == null) { g.applied = null; return true; }
            ChannelVariant tv;
            if (g.paths == null || g.paths.Count == 0 || g.channels == null || !g.channels.TryGetValue(target, out tv) || tv == null) {
                rt.RefreshClassification(g, installed, progress, ct);
            }
            string src = g.applied ?? ChannelRuntime.DetectSourceChannel(g);
            if (!String.Equals(src, target, StringComparison.OrdinalIgnoreCase)) {
                ChannelRuntime.Absorb(g, src);
                rt.SyncChannel(g, target, progress, ct);
                ChannelRuntime.Apply(g, target);
                g.applied = target;
                if (!String.IsNullOrEmpty(label)) notes.Add(label + "：已切回" + ChannelLabel(target) + "登录组件。");
            } else {
                g.applied = target;
            }
            return true;
        } catch (OperationCanceledException) { throw; } catch (Exception ex) {
            notes.Add((String.IsNullOrEmpty(label) ? "客户端" : label) + "：未能自动切回" + ChannelLabel(target) + "登录组件（" + ex.Message + "）；已保留组件仓库，稍后重新应用或还原即可继续。");
            return false;
        }
    }

    // 助手应用配置后调用：只为实际启用的 B 服入口建立组件仓库、预下载另一渠道组件并安装守护；
    // 没有启用任何 B 服入口时自动清理旧仓库和守护，让启动器保持原版状态。
    internal static List<string> Apply(string root, Action<string, int> poster, CancellationToken ct) {
        var notes = new List<string>();
        ChanFiles.InitTls();
        string planFile = PlanPath(root);
        if (!File.Exists(planFile)) throw new IOException("缺少共享包体计划文件，请重试。");
        var plan = ChanFiles.ReadJson<ChannelPlan>(planFile);
        var cfg = LoadOrNewConfig(root);
        string configPath = ConfigPath(root);
        bool anyInstalled = false;
        bool guardNeeded = false;
        var expectedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action<string, long, long> progress = (status, done, total) => {
            if (poster == null) return;
            int pct = total > 0 ? (int)Math.Min(100, done * 100 / total) : -1;
            string text = total > 0 ? String.Format(CultureInfo.InvariantCulture, "{0}（{1:F0} / {2:F0} MB）", status, done / 1048576.0, total / 1048576.0) : status;
            poster(text, pct);
        };

        // ---------------- 默认游戏入口（鸣潮 / 战双） ----------------
        foreach (var kv in plan.games ?? new Dictionary<string, PlanGame>()) {
            string key = kv.Key; var pg = kv.Value;
            if (pg == null) continue;
            GameState existing;
            bool hasExisting = cfg.games.TryGetValue(key, out existing) && existing != null;
            if (!pg.biliEnabled) {
                if (hasExisting) {
                    string keepChannel = IsBili(pg.baseChannel) ? ChanFiles.Bili : ChanFiles.Off;
                    var rt = new ChannelRuntime(cfg, configPath);
                    bool reverted;
                    lock (cfg) {
                        reverted = RevertToChannel(existing, keepChannel, rt, progress, ct, notes, pg.title ?? key);
                        if (reverted) { existing.applied = keepChannel; rt.Save(); }
                    }
                    if (reverted) { ClearDir(existing.store); cfg.games.Remove(key); }
                    else { expectedKeys.Add(key); guardNeeded = true; }
                }
                continue;
            }
            expectedKeys.Add(key);
            guardNeeded = true;
            GameState g;
            bool fresh = !cfg.games.TryGetValue(key, out g) || g == null || !String.Equals(g.dir, pg.dir, StringComparison.OrdinalIgnoreCase) || !String.Equals(g.exe, pg.exe, StringComparison.OrdinalIgnoreCase);
            if (fresh) {
                if (g != null && !String.IsNullOrEmpty(g.store)) ClearDir(g.store);
                g = new GameState();
                cfg.games[key] = g;
            }
            FillGame(g, pg, StoreDirFor(root, key, pg.dir));
            g.baseGame = key;
            string installedVer = ChannelRuntime.InstalledVersion(g);
            if (installedVer == null) {
                g.applied = null; g.paths = new List<string>(); g.classifiedVersion = null;
                continue;
            }
            anyInstalled = true;
            var runtime = new ChannelRuntime(cfg, configPath);
            try {
                lock (cfg) {
                    if (g.classifiedVersion != null && g.classifiedVersion.StartsWith("partial:", StringComparison.Ordinal)) g.nextRefreshTicks = 0;
                    bool partialFresh = g.classifiedVersion == "partial:" + installedVer && DateTime.UtcNow.Ticks < g.nextRefreshTicks;
                    if (!partialFresh && (g.paths == null || g.paths.Count == 0 || g.classifiedVersion != installedVer)) {
                        runtime.RefreshClassification(g, installedVer, progress, ct);
                    }
                    if (g.paths == null || g.paths.Count == 0) throw new InvalidDataException("未能识别渠道差异文件。");
                    string src = ChannelRuntime.DetectSourceChannel(g);
                    // 若共享目录来自另一渠道，先把当前文件收进对应仓库
                    if (g.applied != src) { g.applied = null; }
                    ChannelRuntime.Absorb(g, src);
                    g.applied = src;
                    runtime.Save();
                    string other = src == ChanFiles.Off ? ChanFiles.Bili : ChanFiles.Off;
                    string label = ChannelLabel(src);
                    string rvSrc = null, rvOther = null;
                    if (g.remoteVersion != null) { g.remoteVersion.TryGetValue(src, out rvSrc); g.remoteVersion.TryGetValue(other, out rvOther); }
                    if (rvSrc == installedVer) {
                        var v = g.channels[src];
                        if (!ChannelRuntime.StoreSizesMatch(g, src, v.files, true)) {
                            runtime.SyncChannel(g, src, progress, ct);
                            ChannelRuntime.Apply(g, src);
                        } else {
                            v.version = installedVer;
                            if (!ChannelRuntime.AppliedMatches(g, src)) ChannelRuntime.Apply(g, src);
                        }
                    } else {
                        notes.Add(pg.title + "：检测到官网已有新版本，请先在启动器更新游戏；登录组件会在更新后自动同步。");
                    }
                    runtime.Save();
                    string otherLabel = ChannelLabel(other);
                    if (rvOther == null || rvOther == installedVer) {
                        try {
                            runtime.SyncChannel(g, other, progress, ct);
                            runtime.Save();
                            notes.Add(pg.title + "：共享包体已就绪（当前 " + label + "，已备好 " + otherLabel + " 登录组件，约 " + StoreSizeText(g, other) + "）。");
                        } catch (OperationCanceledException) { throw; } catch (Exception ex) {
                            notes.Add(pg.title + "：共享包体已就绪，但 " + otherLabel + " 登录组件尚未准备好（" + ex.Message + "）；切换到该入口时会自动重试下载。");
                        }
                    } else {
                        notes.Add(pg.title + "：" + otherLabel + " 暂未更新到当前游戏版本，待其更新后再切换该入口。");
                    }
                }
            } catch (OperationCanceledException) { throw; } catch (Exception ex) {
                notes.Add(pg.title + "：共享包体初始化未完成（" + ex.Message + "）；守护会在切换到对应入口时重试。");
            }
        }

        // ---------------- 额外添加的客户端 ----------------
        // 同一游戏、同一目录的官服与 B 服组成一对入口，共用一个组件仓库并自动切服；
        // 只有官服入口的额外客户端使用独立目录，不需要组件仓库或守护。
        var extraItems = (plan.extras ?? new List<PlanExtra>()).Where(e => e != null && e.uid > 0 && !String.IsNullOrEmpty(e.dir) && !String.IsNullOrEmpty(e.channel) && !String.IsNullOrEmpty(e.game)).ToList();
        foreach (var grp in extraItems.GroupBy(e => (e.game ?? "") + "|" + NormDir(e.dir), StringComparer.OrdinalIgnoreCase)) {
            var entries = grp.ToList();
            var byChannel = new Dictionary<string, PlanExtra>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries) if (!byChannel.ContainsKey(e.channel)) byChannel[e.channel] = e;
            var first = entries[0];
            PlanGame basePg;
            if (plan.games == null || !plan.games.TryGetValue(first.game ?? "", out basePg) || basePg == null) continue;
            var groupChannels = new List<string>();
            if (byChannel.ContainsKey(ChanFiles.Off)) groupChannels.Add(ChanFiles.Off);
            if (byChannel.ContainsKey(ChanFiles.Bili)) groupChannels.Add(ChanFiles.Bili);
            if (groupChannels.Count == 0) continue;
            string names = String.Join(" / ", entries.Select(e => e.name).Where(n => !String.IsNullOrEmpty(n)).Distinct());
            if (!groupChannels.Any(IsBili)) {
                // 仅官服：如果之前与 B 服配过对，先确保目录切回官服并清理旧仓库。
                string oldKey = null; GameState oldState = null;
                foreach (var ck in cfg.games) {
                    var cg = ck.Value;
                    if (cg == null || !ck.Key.StartsWith("x", StringComparison.OrdinalIgnoreCase)) continue;
                    if (String.Equals(NormDir(cg.dir), NormDir(first.dir), StringComparison.OrdinalIgnoreCase) && String.Equals(cg.baseGame ?? first.game, first.game, StringComparison.OrdinalIgnoreCase)) { oldKey = ck.Key; oldState = cg; break; }
                }
                if (oldState != null) {
                    var rt = new ChannelRuntime(cfg, configPath);
                    bool reverted;
                    lock (cfg) {
                        reverted = RevertToChannel(oldState, ChanFiles.Off, rt, progress, ct, notes, names);
                        if (reverted) { oldState.applied = ChanFiles.Off; rt.Save(); }
                    }
                    if (reverted) { ClearDir(oldState.store); cfg.games.Remove(oldKey); }
                    else { expectedKeys.Add(oldKey); guardNeeded = true; }
                }
                continue;
            }
            string key = "x" + entries.Min(e => e.uid);
            expectedKeys.Add(key);
            guardNeeded = true;
            string exe = basePg.exe; string dir = first.dir;
            GameState g;
            bool fresh = !cfg.games.TryGetValue(key, out g) || g == null || !String.Equals(g.dir, dir, StringComparison.OrdinalIgnoreCase) || !String.Equals(g.exe, exe, StringComparison.OrdinalIgnoreCase);
            if (fresh) {
                if (g != null && !String.IsNullOrEmpty(g.store)) ClearDir(g.store);
                g = new GameState();
                cfg.games[key] = g;
            }
            g.title = first.name; g.exe = exe; g.dir = dir; g.store = StoreDirFor(root, key, dir);
            g.packFile = basePg.packFile; g.baseGame = first.game;
            g.processNames = basePg.processNames ?? new List<string>();
            g.identities = new Dictionary<string, List<string>> { { ChanFiles.Off, new List<string>() }, { ChanFiles.Bili, new List<string>() } };
            g.gameIds = new Dictionary<string, List<string>> { { ChanFiles.Off, new List<string>() }, { ChanFiles.Bili, new List<string>() } };
            foreach (var e in entries) {
                if (g.identities.ContainsKey(e.channel)) g.identities[e.channel].Add(e.identity);
                if (g.gameIds.ContainsKey(e.channel)) g.gameIds[e.channel].Add(e.gameId);
                g.identities[ChanFiles.Off] = g.identities[ChanFiles.Off] ?? new List<string>();
                g.identities[ChanFiles.Bili] = g.identities[ChanFiles.Bili] ?? new List<string>();
                g.gameIds[ChanFiles.Off] = g.gameIds[ChanFiles.Off] ?? new List<string>();
                g.gameIds[ChanFiles.Bili] = g.gameIds[ChanFiles.Bili] ?? new List<string>();
            }
            g.configUrl = basePg.configUrl; g.backupUrl = basePg.backupUrl; g.legacyDirs = new List<string>();
            if (g.channels == null) g.channels = new Dictionary<string, ChannelVariant>();
            if (g.paths == null) g.paths = new List<string>();
            if (g.remoteVersion == null) g.remoteVersion = new Dictionary<string, string>();
            string localVer = ChannelRuntime.InstalledVersion(g);
            if (localVer == null) {
                g.applied = null; g.paths = new List<string>(); g.classifiedVersion = null;
                notes.Add("额外客户端 " + names + " 尚未安装；在启动器对应入口下载完成后会自动准备对应渠道组件。");
                continue;
            }
            anyInstalled = true;
            var runtime = new ChannelRuntime(cfg, configPath);
            try {
                lock (cfg) {
                    if (g.classifiedVersion != null && g.classifiedVersion.StartsWith("partial:", StringComparison.Ordinal)) g.nextRefreshTicks = 0;
                    bool partialFresh = g.classifiedVersion == "partial:" + localVer && DateTime.UtcNow.Ticks < g.nextRefreshTicks;
                    if (!partialFresh && (g.paths == null || g.paths.Count == 0 || g.classifiedVersion != localVer)) {
                        runtime.RefreshClassification(g, localVer, progress, ct);
                    }
                    if (g.paths == null || g.paths.Count == 0) throw new InvalidDataException("未能识别渠道差异文件。");
                    string src = ChannelRuntime.DetectSourceChannel(g);
                    if (g.applied != src) g.applied = null;
                    ChannelRuntime.Absorb(g, src);
                    g.applied = src;
                    runtime.Save();
                    string primary = groupChannels.Contains(src) ? src : groupChannels[0];
                    ChannelVariant pv;
                    if (g.channels == null || !g.channels.TryGetValue(primary, out pv) || pv == null || pv.files == null) {
                        runtime.RefreshClassification(g, localVer, progress, ct);
                    }
                    string rvPrimary = null;
                    if (g.remoteVersion != null) g.remoteVersion.TryGetValue(primary, out rvPrimary);
                    bool allReady = false;
                    if (rvPrimary == localVer) {
                        var v = g.channels[primary];
                        if (!ChannelRuntime.StoreSizesMatch(g, primary, v.files, true)) {
                            runtime.SyncChannel(g, primary, progress, ct);
                            ChannelRuntime.Apply(g, primary);
                        } else {
                            v.version = localVer;
                            if (!ChannelRuntime.AppliedMatches(g, primary)) ChannelRuntime.Apply(g, primary);
                        }
                        runtime.Save();
                        allReady = true;
                    } else {
                        notes.Add(names + "：检测到新版本，请先在启动器更新该客户端；登录组件会在更新后自动同步。");
                    }
                    foreach (var ch2 in groupChannels.Where(c => !String.Equals(c, primary, StringComparison.OrdinalIgnoreCase))) {
                        string rv2 = null; if (g.remoteVersion != null) g.remoteVersion.TryGetValue(ch2, out rv2);
                        string label2 = ChannelLabel(ch2);
                        if (rv2 == localVer && rvPrimary == localVer) {
                            try {
                                runtime.SyncChannel(g, ch2, progress, ct);
                                runtime.Save();
                            } catch (OperationCanceledException) { throw; } catch (Exception ex) {
                                allReady = false;
                                notes.Add(names + "：" + label2 + " 登录组件尚未准备好（" + ex.Message + "）；切换到该入口时会自动重试下载。");
                            }
                        } else {
                            allReady = false;
                            notes.Add(names + "：" + label2 + " 暂未更新到该客户端版本，待其更新后再切换该入口。");
                        }
                    }
                    if (allReady) {
                        string labels = String.Join(" / ", groupChannels.Select(ChannelLabel));
                        notes.Add("额外客户端已就绪：" + names + "（" + labels + (groupChannels.Count > 1 ? "，共用独立目录并自动切服" : "，独立画面设置目录") + "）。");
                    }
                }
            } catch (OperationCanceledException) { throw; } catch (Exception ex) {
                notes.Add(names + "：额外客户端初始化未完成（" + ex.Message + "）；守护会在选中该入口时重试。");
            }
        }

        // ---------------- 清理已移除的入口 ----------------
        var staleKeys = cfg.games.Keys.Where(k => !expectedKeys.Contains(k)).ToList();
        foreach (var key in staleKeys) {
            GameState g = cfg.games[key];
            if (g == null) { cfg.games.Remove(key); continue; }
            bool claimed = false;
            if (!String.IsNullOrEmpty(g.dir)) {
                foreach (var ek in expectedKeys) {
                    GameState eg;
                    if (cfg.games.TryGetValue(ek, out eg) && eg != null && eg != g && String.Equals(NormDir(eg.dir), NormDir(g.dir), StringComparison.OrdinalIgnoreCase)) { claimed = true; break; }
                }
            }
            bool keepStore = false;
            if (!claimed && !String.IsNullOrEmpty(g.dir)) {
                var rt = new ChannelRuntime(cfg, configPath);
                lock (cfg) {
                    bool reverted = RevertToChannel(g, ChanFiles.Off, rt, progress, ct, notes, g.title ?? key);
                    if (!reverted) keepStore = true;
                }
            }
            if (!keepStore) ClearDir(g.store);
            cfg.games.Remove(key);
        }
        lock (cfg) ChanFiles.WriteJson(configPath, cfg);

        bool adaptivePlan = plan.adaptive;
        string runValue = RunValueName(root, adaptivePlan);
        if (guardNeeded) {
            InstallGuard(root, runValue);
            // 旧目录提示
            foreach (var kv in plan.games ?? new Dictionary<string, PlanGame>()) {
                var pg = kv.Value;
                if (pg != null && pg.legacyDirs != null) foreach (var d in pg.legacyDirs) {
                    if (Directory.Exists(d)) notes.Add("旧目录可在确认游戏正常后手动删除：" + d);
                }
            }
            if (!anyInstalled) notes.Add("尚未检测到完整游戏客户端；在启动器里下载完成后，守护会自动准备对应渠道的登录组件。");
        } else {
            StopGuardFor(GuardPath(root)); RemoveAutostart(runValue);
            try { if (File.Exists(GuardPath(root))) File.Delete(GuardPath(root)); } catch { }
            try { if (Directory.Exists(ChannelsDir(root))) Directory.Delete(ChannelsDir(root), true); } catch { }
            if (adaptivePlan) notes.Add("未添加官服切换入口；已还原 " + (plan.games != null ? String.Join("、", plan.games.Values.Where(x => x != null).Select(x => x.title)) : "B 服") + " 启动器原样。");
            else notes.Add("未添加 B 服入口；无需后台切服守护，已保持启动器官方原样（额外客户端的官服入口除外）。");
        }
        return notes;
    }

    static string StoreSizeText(GameState g, string ch) {
        try {
            string dir = Path.Combine(g.store, ch);
            if (!Directory.Exists(dir)) return "0 MB";
            long sum = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            return String.Format(CultureInfo.InvariantCulture, "{0:F0} MB", sum / 1048576.0);
        } catch { return "?"; }
    }

    // 还原原版前调用：停止该启动器的守护、把游戏目录切回原版默认渠道（官方启动器为官服，B 服单启动器为 B 服）、清理组件仓库与自启动
    internal static List<string> Restore(string root, Action<string, int> poster, CancellationToken ct, string targetChannel = ChanFiles.Off, bool adaptive = false) {
        var notes = new List<string>();
        targetChannel = IsBili(targetChannel) ? ChanFiles.Bili : ChanFiles.Off;
        string targetLabel = ChannelLabel(targetChannel);
        StopGuardFor(GuardPath(root));
        RemoveAutostart(RunValueName(root, adaptive));
        ChanFiles.InitTls();
        string configPath = ConfigPath(root);
        bool ok = true;
        ChannelConfig savedCfg = null;
        if (File.Exists(configPath)) {
            ChannelConfig cfg = null;
            try { cfg = ChanFiles.ReadJson<ChannelConfig>(configPath); } catch { cfg = null; }
            if (cfg != null && cfg.games != null) {
                savedCfg = cfg;
                var runtime = new ChannelRuntime(cfg, configPath);
                Action<string, long, long> progress = (status, done, total) => {
                    if (poster == null) return;
                    int pct = total > 0 ? (int)Math.Min(100, done * 100 / total) : -1;
                    poster(total > 0 ? String.Format(CultureInfo.InvariantCulture, "{0}（{1:F0} / {2:F0} MB）", status, done / 1048576.0, total / 1048576.0) : status, pct);
                };
                foreach (var kv in cfg.games) {
                    var g = kv.Value;
                    if (g == null || String.IsNullOrEmpty(g.dir)) continue;
                    // 额外添加的客户端目录保持它自己的渠道组件（还原后会删除管理仓库，但游戏目录里的链接文件不会丢失）
                    if (kv.Key.StartsWith("x", StringComparison.OrdinalIgnoreCase)) continue;
                    try {
                        if (ChannelRuntime.InstalledVersion(g) == null) { g.applied = null; continue; }
                        string src = g.applied ?? ChannelRuntime.DetectSourceChannel(g);
                        if (!String.Equals(src, targetChannel, StringComparison.OrdinalIgnoreCase)) {
                            ChannelRuntime.Absorb(g, src);
                            runtime.SyncChannel(g, targetChannel, progress, ct);
                            ChannelRuntime.Apply(g, targetChannel);
                        }
                        g.applied = targetChannel;
                    } catch (OperationCanceledException) { throw; } catch (Exception ex) {
                        ok = false; notes.Add((g.title ?? kv.Key) + " 未能自动切回" + targetLabel + "登录组件：" + ex.Message + "；组件仓库已保留，可稍后重试还原。");
                    }
                }
                if (ok) ChanFiles.WriteJson(configPath, cfg);
            }
        }
        if (ok) {
            // 清理所有组件仓库（包括可能位于其他盘符的额外客户端仓库）
            if (savedCfg != null && savedCfg.games != null) {
                foreach (var kv in savedCfg.games) {
                    var g = kv.Value;
                    if (g != null && !String.IsNullOrEmpty(g.store)) ClearDir(g.store);
                }
            }
            try { if (File.Exists(GuardPath(root))) File.Delete(GuardPath(root)); } catch { }
            try { if (Directory.Exists(ChannelsDir(root))) Directory.Delete(ChannelsDir(root), true); } catch { }
        }
        return notes;
    }
}

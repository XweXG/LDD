// File: Portal/PortalHub.cs
// 传送门暂存：把拖到岛上的文件复制到本机缓存目录，记录索引；
// 之后可以把缓存文件再拖出去（Explorer 复制），源文件删掉也不影响。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LDD
{
    internal sealed class PortalItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        // 相对 portal 根目录的子目录名：每个文件一个独立子目录，
        // 拖出去时文件名仍然是原始文件名，不会带一串 id 前缀。
        public string Folder { get; set; } = "";
        public long Size { get; set; }
        public long AddedAt { get; set; }
        public string Source { get; set; } = "";
        // 拖入的是文件夹时整棵目录树一起复制；拖出去时按目录处理。
        public bool IsFolder { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public string CachePath
        {
            get
            {
                try { return Path.Combine(PortalHub.Root, Folder, Name); }
                catch { return ""; }
            }
        }

        public PortalItem Clone() => (PortalItem)MemberwiseClone();
    }

    internal static class PortalHub
    {
        public const int MaxItems = 50;
        public const long MaxFileBytes = 4L * 1024 * 1024 * 1024;   // 单文件/单文件夹 4GB
        private const int MaxFolderFiles = 4000;                    // 单个文件夹里的文件数上限
        private const long MaxTotalBytes = 64L * 1024 * 1024 * 1024;

        /// <summary>递归统计目录大小与文件数，跳过重解析点（junction/symlink），避免死循环。</summary>
        internal static long DirStats(string path, out int files)
        {
            long total = 0;
            int n = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(path))
                {
                    try { total += new FileInfo(f).Length; n++; } catch { }
                }
                foreach (var d in Directory.EnumerateDirectories(path))
                {
                    var di = new DirectoryInfo(d);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    int sub;
                    total += DirStats(d, out sub);
                    n += sub;
                }
            }
            catch { }
            files = n;
            return total;
        }

        private static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
            {
                try { File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true); } catch { }
            }
            foreach (var d in Directory.GetDirectories(src))
            {
                try
                {
                    var di = new DirectoryInfo(d);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    CopyDir(d, Path.Combine(dst, di.Name));
                }
                catch { }
            }
        }

        private static readonly object Sync = new object();
        private static readonly List<PortalItem> _items = new List<PortalItem>();
        private static bool _loaded;

        internal static string Root
        {
            get
            {
                string b = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(b, "LDD", "portal");
            }
        }

        private static string IndexPath => Path.Combine(Root, "portal.json");

        internal static int Count
        {
            get { lock (Sync) return _items.Count; }
        }

        internal static long TotalBytes
        {
            get { lock (Sync) { long s = 0; foreach (var i in _items) s += i.Size; return s; } }
        }

        /// <summary>按加入时间倒序（最新在前）的快照，UI 只读副本。</summary>
        internal static List<PortalItem> Snapshot()
        {
            lock (Sync)
            {
                var list = new List<PortalItem>(_items.Count);
                foreach (var i in _items) list.Add(i.Clone());
                return list;
            }
        }

        internal static void Load()
        {
            lock (Sync)
            {
                if (_loaded) return;
                _loaded = true;
                try
                {
                    if (File.Exists(IndexPath))
                    {
                        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                        var list = JsonSerializer.Deserialize<List<PortalItem>>(File.ReadAllText(IndexPath), opts);
                        if (list != null)
                        {
                            _items.Clear();
                            foreach (var i in list)
                            {
                                if (i == null || string.IsNullOrEmpty(i.Id) || string.IsNullOrEmpty(i.Name)) continue;
                                try
                                {
                                    string p = Path.Combine(Root, i.Folder ?? "", i.Name);
                                    if (!File.Exists(p) && !Directory.Exists(p)) continue;
                                }
                                catch { continue; }
                                _items.Add(i);
                            }
                            _items.Sort((a, b) => b.AddedAt.CompareTo(a.AddedAt));
                        }
                    }
                }
                catch (Exception ex) { Log.W("传送门索引读取失败：" + ex.Message); }
            }
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Root);
                var opts = new JsonSerializerOptions { WriteIndented = true };
                string json;
                lock (Sync) json = JsonSerializer.Serialize(_items, opts);
                string tmp = IndexPath + ".tmp";
                File.WriteAllText(tmp, json);
                try { if (File.Exists(IndexPath)) File.Replace(tmp, IndexPath, IndexPath + ".bak"); else File.Move(tmp, IndexPath); }
                catch
                {
                    try { File.Copy(tmp, IndexPath, true); File.Delete(tmp); } catch { }
                }
            }
            catch (Exception ex) { Log.W("传送门索引写入失败：" + ex.Message); }
        }

        /// <summary>
        /// 把一个真实文件收进缓存。返回 null 表示成功，否则返回跳过原因。
        /// 该函数会做文件复制，调用方应放到后台线程。
        /// </summary>
        internal static string AddOne(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return "空路径";
                bool isDir = Directory.Exists(path);
                if (!isDir && !File.Exists(path)) return "路径不存在";
                long size;
                if (isDir)
                {
                    int files;
                    size = DirStats(path, out files);
                    if (files > MaxFolderFiles) return "文件夹里文件太多（超过 " + MaxFolderFiles + " 个）";
                    if (size > MaxFileBytes) return "文件夹超过 4GB";
                }
                else
                {
                    size = new FileInfo(path).Length;
                    if (size > MaxFileBytes) return "超过 4GB";
                }
                lock (Sync)
                {
                    if (_items.Count >= MaxItems) return "暂存已满（" + MaxItems + " 个）";
                    if (TotalBytes + size > MaxTotalBytes) return "暂存空间已满";
                    // 同一路径、同样大小重复拖入只保留一份，避免反复拖同一个文件把列表撑满。
                    foreach (var old in _items)
                        if (old.Size == size && string.Equals(old.Source ?? "", path, StringComparison.OrdinalIgnoreCase))
                            return "已在传送门里";
                }
                string id = DateTime.Now.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
                string folder = id;
                string dir = Path.Combine(Root, folder);
                Directory.CreateDirectory(dir);
                string name = isDir ? new DirectoryInfo(path).Name : Path.GetFileName(path);
                string dst = Path.Combine(dir, name);
                // 同一个文件名在独立目录里本来就唯一；这里只防止极端残留。
                int n = 1;
                while (isDir ? Directory.Exists(dst) : File.Exists(dst))
                {
                    string stem = Path.GetFileNameWithoutExtension(name);
                    string ext = isDir ? "" : Path.GetExtension(name);
                    name = stem + "_" + n + ext;
                    dst = Path.Combine(dir, name);
                    n++;
                }
                if (isDir) CopyDir(path, dst);
                else File.Copy(path, dst, true);
                var item = new PortalItem
                {
                    Id = id,
                    Name = name,
                    Folder = folder,
                    Size = size,
                    IsFolder = isDir,
                    AddedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                    Source = path
                };
                lock (Sync) _items.Insert(0, item);
                Save();
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        internal static int AddMany(IEnumerable<string> paths, out List<string> skipped)
        {
            skipped = new List<string>();
            int added = 0;
            foreach (var p in paths)
            {
                string err = AddOne(p);
                if (err == null) added++;
                else skipped.Add(Path.GetFileName(p) + "：" + err);
            }
            return added;
        }

        internal static void Clear()
        {
            List<PortalItem> copy;
            lock (Sync) { copy = new List<PortalItem>(_items); _items.Clear(); }
            foreach (var i in copy)
            {
                try
                {
                    string dir = Path.Combine(Root, i.Folder ?? "");
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
                catch { }
            }
            Save();
        }

        internal static void Remove(string id)
        {
            PortalItem hit = null;
            lock (Sync)
            {
                for (int i = 0; i < _items.Count; i++)
                    if (_items[i].Id == id) { hit = _items[i]; _items.RemoveAt(i); break; }
            }
            if (hit != null)
            {
                try
                {
                    string dir = Path.Combine(Root, hit.Folder ?? "");
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                }
                catch { }
                Save();
            }
        }

        internal static PortalItem GetAt(int index)
        {
            lock (Sync)
            {
                if (index < 0 || index >= _items.Count) return null;
                return _items[index].Clone();
            }
        }
    }
}

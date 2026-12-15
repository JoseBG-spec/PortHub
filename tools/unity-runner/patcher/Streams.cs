using System.Text;
using System.Text.Json;

/// <summary>
/// Moves a game's streamed data (the .resS and .resource files that hold its textures, meshes, sounds and videos) out
/// of the APK into a folder on the device, for games whose data is too big for an APK (Darkwood: 2.7 GB of textures
/// and 1.7 GB of sound and video). Every object that streams names its file in the serialized data; that name becomes
/// the full path in the folder. The serialized files themselves stay in the APK.
/// Files over <see cref="Limit"/> are split at object boundaries, so no offset passes 2 GB in the 32-bit player.
/// </summary>
static class Streams
{
    const long Limit = 1900L << 20;

    // class id -> (layout, the field that names the file and range)
    static readonly Dictionary<int, (string Type, string Field)> Streamed = new()
    {
        [28] = ("Texture2D", "m_StreamData"), [89] = ("Cubemap", "m_StreamData"), [117] = ("Texture3D", "m_StreamData"),
        [187] = ("Texture2DArray", "m_StreamData"), [43] = ("Mesh", "m_StreamData"),
        [83] = ("AudioClip", "m_Resource"), [329] = ("VideoClip", "m_ExternalResources"),
    };

    sealed record Ref(UnityFile.Obj Obj, JsonElement Layout, Dictionary<string, object?> Value, string Field, string Name, long Offset, long Size);

    public static bool IsStream(string name) => name.EndsWith(".resS") || name.EndsWith(".resource");

    /// <param name="source">The game's own data folder, when the stream files were left there (PREP_STREAMS=1). They
    /// are only read, and a part already in outDir (same size, not older) isn't written again.</param>
    public static void Move(string data, string outDir, string deviceDir, string? source = null)
    {
        Directory.CreateDirectory(outDir);
        var streams = Directory.GetFiles(source ?? data).Where(IsStream)
            .ToDictionary(f => Path.GetFileName(f), StringComparer.Ordinal);
        if (streams.Count == 0) { Console.WriteLine("no streamed data"); return; }
        var marks = new[] { Encoding.ASCII.GetBytes(".resS"), Encoding.ASCII.GetBytes(".resource") };
        var files = new Dictionary<string, (UnityFile File, List<Ref> Refs)>();
        foreach (var f in Directory.GetFiles(data).Where(f => Path.GetExtension(f) is "" or ".assets").OrderBy(f => f, StringComparer.Ordinal))
        {
            var raw = File.ReadAllBytes(f);
            if (!marks.Any(m => raw.AsSpan().IndexOf(m) >= 0)) continue;
            UnityFile uf;
            try { uf = new UnityFile(raw); } catch (Exception e) when (Path.GetExtension(f) == "") { Console.WriteLine($"  {Path.GetFileName(f)}: skipped ({e.Message})"); continue; }
            var refs = new List<Ref>();
            foreach (var o in uf.Objects)
            {
                if (!Streamed.TryGetValue(o.ClassId, out var s) || !marks.Any(m => o.Data.AsSpan().IndexOf(m) >= 0)) continue;
                var layout = o.Layout ?? Gles3.StrippedLayout(uf, s.Type) ?? throw new Exception($"no layout for {s.Type} (Unity {uf.UnityVersion})");
                var v = TypeTree.Read(o.Data, layout);
                var r = (Dictionary<string, object?>)v[s.Field]!;
                bool audio = r.ContainsKey("m_Source");
                var name = (string)r[audio ? "m_Source" : "path"]!;
                if (name == "") continue;
                if (!streams.ContainsKey(name)) throw new Exception($"{Path.GetFileName(f)}: {s.Type} {o.PathId} streams from {name}, which isn't there");
                refs.Add(new Ref(o, layout, v, s.Field, name, Convert.ToInt64(r[audio ? "m_Offset" : "offset"]), Convert.ToInt64(r[audio ? "m_Size" : "size"])));
            }
            files[f] = (uf, refs);
        }

        // Where each range goes: (part, offset in it). Ranges are cut into parts in file order, keeping overlaps together.
        var parts = new Dictionary<string, List<long>>();   // stream -> the parts' start offsets
        foreach (var g in files.Values.SelectMany(x => x.Refs).GroupBy(r => r.Name))
        {
            var starts = parts[g.Key] = new() { 0 };
            if (new FileInfo(streams[g.Key]).Length <= Limit) continue;
            long end = 0;
            foreach (var r in g.OrderBy(r => r.Offset))
            {
                if (r.Offset + r.Size - starts[^1] > Limit)
                {
                    if (r.Offset < end) throw new Exception($"{g.Key}: can't be split at {r.Offset}");
                    starts.Add(r.Offset);
                }
                end = Math.Max(end, r.Offset + r.Size);
            }
        }
        string PartName(string name, int i) => i == 0 ? name : $"{name}.{i}";

        int moved = 0;
        foreach (var (path, (uf, refs)) in files)
        {
            if (refs.Count == 0) continue;
            foreach (var r in refs)
            {
                var starts = parts[r.Name];
                int i = starts.FindLastIndex(s => s <= r.Offset);
                var d = (Dictionary<string, object?>)r.Value[r.Field]!;
                bool audio = d.ContainsKey("m_Source");
                d[audio ? "m_Source" : "path"] = deviceDir.TrimEnd('/') + "/" + PartName(r.Name, i);
                d[audio ? "m_Offset" : "offset"] = (ulong)(r.Offset - starts[i]);
                r.Obj.Data = TypeTree.Write(r.Value, r.Layout);
                moved++;
            }
            File.WriteAllBytes(path, uf.Save());
        }
        // "stored at d of t MB" lines: PortHub shows them, and stops a tool that prints nothing for three minutes.
        long total = streams.Values.Sum(f => new FileInfo(f).Length), done = 0, shown = 0;
        foreach (var (name, path) in streams)
        {
            if (!parts.TryGetValue(name, out var starts)) { Console.WriteLine($"  {name}: nothing streams from it, left out"); if (source == null) File.Delete(path); continue; }
            var buf = new byte[1 << 20];
            using (var src = File.OpenRead(path))
                for (int i = 0; i < starts.Count; i++)
                {
                    long left = (i + 1 < starts.Count ? starts[i + 1] : src.Length) - starts[i];
                    src.Position = starts[i];
                    var to = Path.Combine(outDir, PartName(name, i));
                    if (source != null && File.Exists(to) && new FileInfo(to).Length == left && File.GetLastWriteTimeUtc(to) >= File.GetLastWriteTimeUtc(path))
                    {
                        done += left;
                        Console.WriteLine($"kept {PartName(name, i)}: {left >> 20} MB");
                        continue;
                    }
                    using (var o = File.Create(to + ".part"))
                        while (left > 0)
                        {
                            int n = src.Read(buf, 0, (int)Math.Min(buf.Length, left));
                            if (n <= 0) throw new Exception($"{name} ends early");
                            o.Write(buf, 0, n); left -= n; done += n;
                            if (done - shown >= 32L << 20) { shown = done; Console.WriteLine($"stored at {done >> 20} of {total >> 20} MB"); }
                        }
                    File.Move(to + ".part", to, true);
                    Console.WriteLine($"stored {PartName(name, i)}: {new FileInfo(to).Length >> 20} MB");
                }
            if (source == null) File.Delete(path);
        }
        // Parts left by another version of the game.
        var wanted = parts.SelectMany(p => p.Value.Select((_, i) => PartName(p.Key, i))).ToHashSet(StringComparer.Ordinal);
        if (source != null)
            foreach (var f in Directory.GetFiles(outDir))
                if (Path.GetFileName(f) is var n && !wanted.Contains(n) && (n.Contains(".resS") || n.Contains(".resource"))) File.Delete(f);
        Console.WriteLine($"{moved} objects in {files.Values.Count(x => x.Refs.Count > 0)} files stream from {deviceDir}");
    }
}

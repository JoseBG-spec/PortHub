// Streaming PCM sources over embedded media. Everything decodes on the fly: ADPCM is cheap, and Vorbis
// decodes one packet at a time. Short Vorbis sounds are cached fully decoded because they repeat (gunshots).
using System;
using System.Collections.Generic;

namespace PortHub.AkPlayer
{
    public abstract class PcmSource
    {
        public int Channels, Rate, Length;    // Length in frames (0 if unknown)
        public int LoopStart, LoopEnd;        // frames; LoopEnd = Length when the whole file loops
        /// <summary>Reads up to frames interleaved frames; returns how many were read (0 at the end).</summary>
        public abstract int Read(float[] dst, int offset, int frames);
        public abstract void Seek(int frame);
        public int[] HdrPos; public float[] HdrDb;   // HDR loudness envelope, if the media has one

        /// <summary>Envelope level (dB) at a source frame; 0 when there is no envelope.</summary>
        public float HdrAt(int frame)
        {
            if (HdrPos == null) return 0;
            int n = HdrPos.Length;
            if (frame <= HdrPos[0]) return HdrDb[0];
            for (int k = 1; k < n; k++)
                if (frame < HdrPos[k]) return HdrDb[k - 1] + (HdrDb[k] - HdrDb[k - 1]) * (frame - HdrPos[k - 1]) / (float)Math.Max(1, HdrPos[k] - HdrPos[k - 1]);
            return HdrDb[n - 1];
        }
    }

    public sealed class AdpcmSource : PcmSource
    {
        readonly Wem w; readonly int blocks; int block, inBlock; readonly float[] buf;
        public AdpcmSource(Wem wem)
        {
            w = wem; Channels = w.Channels; Rate = w.SampleRate;
            blocks = w.DataSize / (ImaAdpcm.BlockBytes * Channels);
            Length = blocks * ImaAdpcm.BlockSamples;
            LoopStart = w.LoopStart >= 0 ? w.LoopStart : 0; LoopEnd = w.LoopEnd > 0 ? Math.Min(w.LoopEnd, Length) : Length;
            buf = new float[ImaAdpcm.BlockSamples * Channels];
            Seek(0);
        }
        public override void Seek(int frame)
        {
            block = frame / ImaAdpcm.BlockSamples; inBlock = frame % ImaAdpcm.BlockSamples;
            if (block < blocks) ImaAdpcm.DecodeBlock(w.Buf, w.DataOffset + block * ImaAdpcm.BlockBytes * Channels, Channels, buf, 0);
        }
        public override int Read(float[] dst, int offset, int frames)
        {
            int done = 0;
            while (done < frames && block < blocks)
            {
                int n = Math.Min(frames - done, ImaAdpcm.BlockSamples - inBlock);
                Array.Copy(buf, inBlock * Channels, dst, offset + done * Channels, n * Channels);
                done += n; inBlock += n;
                if (inBlock == ImaAdpcm.BlockSamples)
                {
                    block++; inBlock = 0;
                    if (block < blocks) ImaAdpcm.DecodeBlock(w.Buf, w.DataOffset + block * ImaAdpcm.BlockBytes * Channels, Channels, buf, 0);
                }
            }
            return done;
        }
    }

    public sealed class VorbisSource : PcmSource
    {
        readonly VorbisDecoder dec; readonly float[] pkt; int pktLen, pktPos, pos;
        public VorbisSource(Wem w, List<byte[]> books)
        {
            dec = new VorbisDecoder(w, books);
            Channels = dec.Channels; Rate = dec.SampleRate; Length = dec.TotalSamples;
            LoopStart = w.LoopStart >= 0 ? w.LoopStart : 0; LoopEnd = w.LoopEnd > 0 ? Math.Min(w.LoopEnd, Length) : Length;
            pkt = new float[4096 * Channels];
        }
        public override void Seek(int frame)
        {
            dec.Reset(); pktLen = pktPos = 0; pos = 0;
            var tmp = new float[4096 * Channels];
            while (pos < frame) { int n = Read(tmp, 0, Math.Min(4096, frame - pos)); if (n == 0) break; }
        }
        public override int Read(float[] dst, int offset, int frames)
        {
            int done = 0;
            while (done < frames)
            {
                if (pktPos == pktLen)
                {
                    int got = dec.DecodePacket(pkt, 0);
                    if (got < 0) break;
                    pktLen = got; pktPos = 0;
                    continue;
                }
                int n = Math.Min(frames - done, pktLen - pktPos);
                Array.Copy(pkt, pktPos * Channels, dst, offset + done * Channels, n * Channels);
                done += n; pktPos += n; pos += n;
            }
            return done;
        }
    }

    public sealed class MemorySource : PcmSource
    {
        readonly float[] pcm; int pos;
        public MemorySource(float[] data, int ch, int rate, int loopStart, int loopEnd)
        {
            pcm = data; Channels = ch; Rate = rate; Length = data.Length / ch;
            LoopStart = loopStart; LoopEnd = loopEnd > 0 ? Math.Min(loopEnd, Length) : Length;
        }
        public override void Seek(int frame) { pos = Math.Max(0, Math.Min(frame, Length)); }
        public override int Read(float[] dst, int offset, int frames)
        {
            int n = Math.Min(frames, Length - pos);
            Array.Copy(pcm, pos * Channels, dst, offset, n * Channels);
            pos += n; return n;
        }
    }

    /// <summary>Finds media by source id across loaded banks and opens sources.</summary>
    public sealed class MediaLibrary
    {
        readonly Dictionary<uint, Wem> wems = new Dictionary<uint, Wem>();
        readonly Dictionary<uint, float[]> cache = new Dictionary<uint, float[]>();
        readonly LinkedList<uint> cacheOrder = new LinkedList<uint>();
        readonly Dictionary<uint, LinkedListNode<uint>> cacheNodes = new Dictionary<uint, LinkedListNode<uint>>();
        readonly LinkedList<uint> wemOrder = new LinkedList<uint>();
        readonly Dictionary<uint, LinkedListNode<uint>> wemNodes = new Dictionary<uint, LinkedListNode<uint>>();
        public List<byte[]> Codebooks;
        public string StreamFolder;   // for streamed media: <folder>/<id>.wem
        long cachedFloats; const long CacheLimit = 4L * 1024 * 1024; // floats (16 MB)
        long wemBytes; const long WemCacheLimit = 16L * 1024 * 1024; // raw .wem bytes (16 MB)

        readonly Dictionary<uint, Bank> inFile = new Dictionary<uint, Bank>();   // media left in its bank file

        public void AddBank(Bank b)
        {
            lock (wems)
                foreach (var kv in b.Media)
                {
                    if (b.File != null)
                    {
                        inFile[kv.Key] = b;
                        Wem old;
                        if (wems.TryGetValue(kv.Key, out old))
                        {
                            wems.Remove(kv.Key);
                            LinkedListNode<uint> node;
                            if (wemNodes.TryGetValue(kv.Key, out node))
                            {
                                wemOrder.Remove(node);
                                wemNodes.Remove(kv.Key);
                                if (old != null && old.Buf != null) wemBytes -= old.Buf.Length;
                            }
                        }
                        continue;
                    }
                    try { wems[kv.Key] = Wem.Parse(b.Data, kv.Value.Key, kv.Value.Value); } catch { }
                }
        }

        public PcmSource Open(uint sourceId)
        {
            return OpenRaw(sourceId);
        }

        PcmSource OpenRaw(uint sourceId)
        {
            Wem w;
            lock (wems)
            {
                if (wems.TryGetValue(sourceId, out w))
                {
                    LinkedListNode<uint> node;
                    if (wemNodes.TryGetValue(sourceId, out node))
                    {
                        wemOrder.Remove(node);
                        wemOrder.AddLast(node);
                    }
                }
                else if (inFile.ContainsKey(sourceId))
                {
                    int o; var d = inFile[sourceId].ReadMedia(sourceId, out o);
                    w = Wem.Parse(d, o, inFile[sourceId].Media[sourceId].Value);
                    CacheWemLocked(sourceId, w);
                }
                else
                {
                    string path = StreamFolder != null ? System.IO.Path.Combine(StreamFolder, sourceId + ".wem") : null;
                    if (path == null || !System.IO.File.Exists(path)) return null;
                    var bytes = System.IO.File.ReadAllBytes(path);
                    w = Wem.Parse(bytes, 0, bytes.Length);
                    CacheWemLocked(sourceId, w);
                }
            }
            PcmSource s = null;
            if (w.Codec == WemCodec.ImaAdpcm) s = new AdpcmSource(w);
            else if (w.Codec == WemCodec.Vorbis && Codebooks != null)
            {
                float[] pcm;
                lock (cache)
                {
                    if (cache.TryGetValue(sourceId, out pcm))
                    {
                        LinkedListNode<uint> node;
                        if (cacheNodes.TryGetValue(sourceId, out node))
                        {
                            cacheOrder.Remove(node);
                            cacheOrder.AddLast(node);
                        }
                        s = new MemorySource(pcm, w.Channels, w.SampleRate, Math.Max(0, w.LoopStart), w.LoopEnd);
                    }
                }
                if (s == null)
                {
                    var src = new VorbisSource(w, Codebooks);
                    if (src.Length > 0 && src.Length <= w.SampleRate * 3 && (long)src.Length * src.Channels <= CacheLimit)
                    {
                        pcm = new float[src.Length * src.Channels];
                        int n = src.Read(pcm, 0, src.Length);
                        if (n < src.Length) Array.Resize(ref pcm, n * src.Channels);
                        lock (cache)
                        {
                            if (!cache.ContainsKey(sourceId) && pcm.Length <= CacheLimit)
                            {
                                while (cachedFloats + pcm.Length > CacheLimit && cacheOrder.First != null)
                                {
                                    uint evict = cacheOrder.First.Value;
                                    cacheOrder.RemoveFirst();
                                    cacheNodes.Remove(evict);
                                    float[] oldPcm;
                                    if (cache.TryGetValue(evict, out oldPcm))
                                    {
                                        cache.Remove(evict);
                                        cachedFloats -= oldPcm.Length;
                                    }
                                }
                                cache[sourceId] = pcm;
                                cacheNodes[sourceId] = cacheOrder.AddLast(sourceId);
                                cachedFloats += pcm.Length;
                            }
                        }
                        s = new MemorySource(pcm, w.Channels, w.SampleRate, Math.Max(0, w.LoopStart), w.LoopEnd);
                    }
                    else
                    {
                        s = src;
                    }
                }
            }
            if (s != null) { s.HdrPos = w.HdrPos; s.HdrDb = w.HdrDb; }
            return s;
        }

        void CacheWemLocked(uint sourceId, Wem w)
        {
            if (w == null || w.Buf == null || w.Buf.Length > WemCacheLimit) return;
            int len = w.Buf.Length;
            while (wemBytes + len > WemCacheLimit && wemOrder.First != null)
            {
                uint evict = wemOrder.First.Value;
                wemOrder.RemoveFirst();
                wemNodes.Remove(evict);
                Wem old;
                if (wems.TryGetValue(evict, out old))
                {
                    wems.Remove(evict);
                    if (old != null && old.Buf != null) wemBytes -= old.Buf.Length;
                }
            }
            wems[sourceId] = w;
            wemNodes[sourceId] = wemOrder.AddLast(sourceId);
            wemBytes += len;
        }
    }
}

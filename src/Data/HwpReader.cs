using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace GongmunHelper.Data
{
    /// <summary>
    /// 한글 5.0 문서(.hwp)에서 표를 읽는다. 한글 프로그램 없이, 공개된 파일 형식(한글 문서 파일 구조 5.0)대로
    /// OLE 복합 파일 → BodyText/Section 스트림(압축 해제) → 레코드(표·칸·문단 글자)를 읽는다.
    /// 결과는 .hwpx 읽기와 같은 모양(표 → 줄 → 칸 글자, 합친 칸은 채움)이다. 매크로·스크립트는 실행하지 않는다.
    /// </summary>
    public static class HwpReader
    {
        private const int TagBegin = 0x10;
        private const int TagParaText = TagBegin + 51;    // 67
        private const int TagCtrlHeader = TagBegin + 55;  // 71
        private const int TagListHeader = TagBegin + 56;  // 72
        private const int TagTable = TagBegin + 61;       // 77
        private static readonly uint CtrlTable = ('t' << 24) | ('b' << 16) | ('l' << 8) | ' ';

        private const int MaxSections = 200;
        private const long MaxStreamBytes = 64L * 1024 * 1024;

        public sealed class HwpException : Exception
        {
            /// <summary>사용자에게 보여 줄 쉬운 말</summary>
            public string UserMessage { get; }
            public HwpException(string userMessage) : base("hwp_unreadable") { UserMessage = userMessage; }
        }

        public static List<List<string[]>> Tables(string path) => Tables(File.ReadAllBytes(path));

        public static List<List<string[]>> Tables(byte[] file)
        {
            var cfb = new CompoundFile(file);
            byte[] header = cfb.Read("FileHeader") ?? throw new HwpException("한글 문서가 아니거나 손상된 파일이에요.");
            if (header.Length < 40 || !Encoding.ASCII.GetString(header, 0, 17).StartsWith("HWP Document File", StringComparison.Ordinal))
                throw new HwpException("한글 문서가 아니거나 손상된 파일이에요.");
            uint props = BitConverter.ToUInt32(header, 36);
            bool compressed = (props & 1) != 0;
            if ((props & 2) != 0) throw new HwpException("암호가 걸린 한글 문서라 읽을 수 없어요.");
            if ((props & 4) != 0) throw new HwpException("배포용 한글 문서라 내용을 읽을 수 없어요. 한글에서 다른 이름으로 저장해 주세요.");

            var tables = new List<List<string[]>>();
            for (int i = 0; i < MaxSections; i++)
            {
                byte[] raw = cfb.Read("BodyText/Section" + i);
                if (raw == null) break;
                byte[] data = compressed ? Inflate(raw) : raw;
                tables.AddRange(TablesInSection(ParseRecords(data)));
            }
            return tables;
        }

        /// <summary>진단용: 문서 구조 요약(속성, 구역 수, 레코드 수, 조절 문자 종류별 개수). 글자 내용은 넣지 않는다.</summary>
        public static string Inspect(string path)
        {
            var cfb = new CompoundFile(File.ReadAllBytes(path));
            byte[] header = cfb.Read("FileHeader");
            if (header == null || header.Length < 40) return "FileHeader 없음";
            uint ver = BitConverter.ToUInt32(header, 32), props = BitConverter.ToUInt32(header, 36);
            var sb = new StringBuilder($"버전 {ver >> 24}.{(ver >> 16) & 0xFF}.{(ver >> 8) & 0xFF}.{ver & 0xFF}, 속성 0x{props:X}");
            for (int i = 0; i < MaxSections; i++)
            {
                byte[] raw = cfb.Read("BodyText/Section" + i);
                if (raw == null) { sb.Append($", 구역 {i}개"); break; }
                var recs = ParseRecords((props & 1) != 0 ? Inflate(raw) : raw);
                var ctrls = recs.Where(r => r.Tag == TagCtrlHeader && r.Data.Length >= 4)
                    .GroupBy(r => { uint id = BitConverter.ToUInt32(r.Data, 0); return new string(new[] { (char)(id >> 24), (char)((id >> 16) & 0xFF), (char)((id >> 8) & 0xFF), (char)(id & 0xFF) }); })
                    .Select(g => $"{g.Key.Trim()}:{g.Count()}");
                sb.Append($"\n   구역{i}: 레코드 {recs.Count}, 표 레코드 {recs.Count(r => r.Tag == TagTable)}, 조절 [{string.Join(" ", ctrls)}]");
            }
            return sb.ToString();
        }

        // ── 레코드 ─────────────────────────────────────────────

        internal struct Rec
        {
            public int Tag, Level;
            public byte[] Data;
        }

        internal static List<Rec> ParseRecords(byte[] d)
        {
            var list = new List<Rec>();
            int p = 0;
            while (p + 4 <= d.Length)
            {
                uint h = BitConverter.ToUInt32(d, p);
                p += 4;
                int tag = (int)(h & 0x3FF), level = (int)((h >> 10) & 0x3FF);
                long size = (h >> 20) & 0xFFF;
                if (size == 0xFFF)
                {
                    if (p + 4 > d.Length) break;
                    size = BitConverter.ToUInt32(d, p);
                    p += 4;
                }
                if (size < 0 || p + size > d.Length) break;
                var data = new byte[size];
                Buffer.BlockCopy(d, p, data, 0, (int)size);
                p += (int)size;
                list.Add(new Rec { Tag = tag, Level = level, Data = data });
            }
            return list;
        }

        /// <summary>문단 글자(UTF-16)에서 조절 문자를 빼고 글자만. 탭은 공백으로.</summary>
        internal static string ParaText(byte[] b)
        {
            var sb = new StringBuilder(b.Length / 2);
            int n = b.Length / 2;
            for (int i = 0; i < n; i++)
            {
                char c = (char)(b[i * 2] | (b[i * 2 + 1] << 8));
                if (c >= 32) { sb.Append(c); continue; }
                switch (c)
                {
                    case '\0': case '\n': case '\r':
                    case (char)24: case (char)25: case (char)26: case (char)27:
                    case (char)28: case (char)29: case (char)30: case (char)31:
                        if (c == (char)30 || c == (char)31) sb.Append(' ');   // 묶음 빈칸·고정폭 빈칸
                        break;                                                // 1글자짜리 조절 문자
                    default:
                        if (c == '\t') sb.Append(' ');
                        i += 7;                                               // 8글자짜리 조절 문자(표·그림·탭 등)
                        break;
                }
            }
            return sb.ToString();
        }

        private static List<List<string[]>> TablesInSection(List<Rec> recs)
        {
            var tables = new List<List<string[]>>();
            for (int i = 0; i < recs.Count; i++)
            {
                var r = recs[i];
                if (r.Tag != TagCtrlHeader || r.Data.Length < 4 || BitConverter.ToUInt32(r.Data, 0) != CtrlTable) continue;
                var t = ReadTable(recs, i);
                if (t != null) tables.Add(t);
                // 칸 안의 표(중첩)도 이어서 따로 읽도록 i를 건너뛰지 않는다
            }
            return tables;
        }

        private static List<string[]> ReadTable(List<Rec> recs, int ctrlIndex)
        {
            int L = recs[ctrlIndex].Level;
            int end = ctrlIndex + 1;
            while (end < recs.Count && recs[end].Level > L) end++;

            int rows = 0, cols = 0;
            for (int i = ctrlIndex + 1; i < end; i++)
                if (recs[i].Tag == TagTable && recs[i].Level == L + 1 && recs[i].Data.Length >= 8)
                {
                    rows = BitConverter.ToUInt16(recs[i].Data, 4);
                    cols = BitConverter.ToUInt16(recs[i].Data, 6);
                    break;
                }
            if (rows <= 0 || cols <= 0 || rows > 5000 || cols > 200) return null;

            var grid = new SortedDictionary<int, SortedDictionary<int, string>>();
            int seq = 0;
            for (int i = ctrlIndex + 1; i < end; i++)
            {
                if (recs[i].Tag != TagListHeader || recs[i].Level != L + 1) continue;
                var cell = CellAddr(recs[i].Data, rows, cols) ?? (seq / cols, seq % cols, 1, 1);
                seq++;
                // 이 칸의 문단: 다음 칸 시작 전까지, 칸 바로 아래 단계(L+2)의 문단 글자만 (중첩 표 글자는 뺌)
                var paras = new List<string>();
                for (int j = i + 1; j < end; j++)
                {
                    if (recs[j].Level <= L + 1 && recs[j].Tag == TagListHeader) break;
                    if (recs[j].Tag == TagParaText && recs[j].Level == L + 2)
                    {
                        string s = ParaText(recs[j].Data).Trim();
                        if (s.Length > 0) paras.Add(s);
                    }
                }
                string text = string.Join("\n", paras);
                int rs = Math.Max(1, Math.Min(500, cell.rs)), cs = Math.Max(1, Math.Min(50, cell.cs));
                for (int dr = 0; dr < rs; dr++)
                    for (int dc = 0; dc < cs; dc++)
                    {
                        if (!grid.TryGetValue(cell.r + dr, out var row)) grid[cell.r + dr] = row = new SortedDictionary<int, string>();
                        row[cell.c + dc] = text;
                    }
            }

            var outp = new List<string[]>();
            foreach (var row in grid.Values)
            {
                int n = Math.Min(60, row.Keys.Max() + 1);
                var arr = new string[n];
                foreach (var kv in row) if (kv.Key < n) arr[kv.Key] = kv.Value;
                outp.Add(arr);
            }
            return outp;
        }

        /// <summary>
        /// 칸 정보(열·줄 주소, 합침). 문서 버전에 따라 목록 머리 길이가 6 또는 8바이트라
        /// 두 위치를 모두 보고 표 크기 안에 맞는 쪽을 쓴다.
        /// </summary>
        private static (int r, int c, int rs, int cs)? CellAddr(byte[] d, int rows, int cols)
        {
            foreach (int off in new[] { 8, 6 })
            {
                if (d.Length < off + 8) continue;
                int c = BitConverter.ToUInt16(d, off), r = BitConverter.ToUInt16(d, off + 2);
                int cs = BitConverter.ToUInt16(d, off + 4), rs = BitConverter.ToUInt16(d, off + 6);
                if (c < cols && r < rows && cs >= 1 && rs >= 1 && c + cs <= cols && r + rs <= rows) return (r, c, rs, cs);
            }
            return null;
        }

        private static byte[] Inflate(byte[] raw)
        {
            try
            {
                using (var src = new MemoryStream(raw))
                using (var z = new DeflateStream(src, CompressionMode.Decompress))
                using (var outp = new MemoryStream())
                {
                    var buf = new byte[81920];
                    int n;
                    while ((n = z.Read(buf, 0, buf.Length)) > 0)
                    {
                        outp.Write(buf, 0, n);
                        if (outp.Length > MaxStreamBytes) throw new HwpException("문서가 너무 커서 읽지 못했어요.");
                    }
                    return outp.ToArray();
                }
            }
            catch (InvalidDataException) { throw new HwpException("한글 문서의 본문을 풀지 못했어요. 손상된 파일일 수 있어요."); }
        }

        // ── OLE 복합 파일 (Compound File Binary) 최소 읽기 ─────────────

        internal sealed class CompoundFile
        {
            private const uint EndOfChain = 0xFFFFFFFE, FreeSect = 0xFFFFFFFF;
            private readonly byte[] _f;
            private readonly int _sectorSize, _miniSize;
            private readonly uint _miniCutoff;
            private readonly List<uint> _fat = new List<uint>();
            private readonly List<uint> _miniFat = new List<uint>();
            private readonly List<Entry> _entries = new List<Entry>();
            private byte[] _miniStream;

            private sealed class Entry
            {
                public string Name; public byte Type; public uint Left, Right, Child, Start; public long Size;
            }

            public CompoundFile(byte[] f)
            {
                _f = f;
                byte[] sig = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
                if (f.Length < 512 || !sig.SequenceEqual(f.Take(8))) throw new HwpException("한글 5.0 문서(.hwp)가 아니에요. 아주 오래된 한글 문서는 한글에서 다시 저장해 주세요.");
                int shift = BitConverter.ToUInt16(f, 0x1E);
                if (shift != 9 && shift != 12) throw new HwpException("한글 문서가 아니거나 손상된 파일이에요.");
                _sectorSize = 1 << shift;
                _miniSize = 1 << BitConverter.ToUInt16(f, 0x20);
                uint numFat = BitConverter.ToUInt32(f, 0x2C);
                uint firstDir = BitConverter.ToUInt32(f, 0x30);
                _miniCutoff = BitConverter.ToUInt32(f, 0x38);
                uint firstMiniFat = BitConverter.ToUInt32(f, 0x3C);
                uint firstDifat = BitConverter.ToUInt32(f, 0x44);
                uint numDifat = BitConverter.ToUInt32(f, 0x48);

                // FAT 섹터 목록 (머리의 109개 + DIFAT 사슬)
                var fatSectors = new List<uint>();
                for (int i = 0; i < 109 && fatSectors.Count < numFat; i++)
                {
                    uint s = BitConverter.ToUInt32(f, 0x4C + i * 4);
                    if (s != FreeSect) fatSectors.Add(s);
                }
                uint d = firstDifat;
                for (uint k = 0; k < numDifat && d != EndOfChain && d != FreeSect && k < 10000; k++)
                {
                    int per = _sectorSize / 4 - 1;
                    for (int i = 0; i < per && fatSectors.Count < numFat; i++)
                    {
                        uint s = U32(SectorOffset(d) + i * 4);
                        if (s != FreeSect) fatSectors.Add(s);
                    }
                    d = U32(SectorOffset(d) + per * 4);
                }
                foreach (var s in fatSectors)
                    for (int i = 0; i < _sectorSize / 4; i++) _fat.Add(U32(SectorOffset(s) + i * 4));

                byte[] mf = ReadChain(firstMiniFat, long.MaxValue);
                for (int i = 0; i + 4 <= mf.Length; i += 4) _miniFat.Add(BitConverter.ToUInt32(mf, i));

                byte[] dir = ReadChain(firstDir, long.MaxValue);
                for (int i = 0; i + 128 <= dir.Length; i += 128)
                {
                    int nameLen = BitConverter.ToUInt16(dir, i + 64);
                    string name = nameLen >= 2 && nameLen <= 64 ? Encoding.Unicode.GetString(dir, i, nameLen - 2) : "";
                    _entries.Add(new Entry
                    {
                        Name = name,
                        Type = dir[i + 66],
                        Left = BitConverter.ToUInt32(dir, i + 68),
                        Right = BitConverter.ToUInt32(dir, i + 72),
                        Child = BitConverter.ToUInt32(dir, i + 76),
                        Start = BitConverter.ToUInt32(dir, i + 116),
                        Size = _sectorSize == 512 ? BitConverter.ToUInt32(dir, i + 120) : (long)BitConverter.ToUInt64(dir, i + 120),
                    });
                }
                if (_entries.Count == 0 || _entries[0].Type != 5) throw new HwpException("한글 문서가 아니거나 손상된 파일이에요.");
            }

            private int SectorOffset(uint s)
            {
                long off = ((long)s + 1) * _sectorSize;
                if (off + _sectorSize > _f.Length) throw new HwpException("한글 문서가 손상되었어요.");
                return (int)off;
            }

            private uint U32(int off) => BitConverter.ToUInt32(_f, off);

            private byte[] ReadChain(uint start, long size)
            {
                using (var ms = new MemoryStream())
                {
                    uint s = start;
                    int guard = 0;
                    while (s != EndOfChain && s != FreeSect && ms.Length < size)
                    {
                        if (s >= _fat.Count && _fat.Count > 0) throw new HwpException("한글 문서가 손상되었어요.");
                        if (++guard > _f.Length / _sectorSize + 2) throw new HwpException("한글 문서가 손상되었어요.");
                        ms.Write(_f, SectorOffset(s), _sectorSize);
                        if (_fat.Count == 0) break;   // FAT를 읽기 전(첫 FAT 섹터 읽는 중)에는 한 섹터만
                        s = _fat[(int)s];
                    }
                    var b = ms.ToArray();
                    if (size != long.MaxValue && b.Length > size) Array.Resize(ref b, (int)size);
                    return b;
                }
            }

            private byte[] ReadMini(uint start, long size)
            {
                if (_miniStream == null) _miniStream = ReadChain(_entries[0].Start, _entries[0].Size);
                var outp = new byte[size];
                uint s = start;
                long pos = 0;
                int guard = 0;
                while (pos < size && s != EndOfChain && s != FreeSect)
                {
                    if (s >= _miniFat.Count || ++guard > _miniFat.Count + 1) throw new HwpException("한글 문서가 손상되었어요.");
                    long off = (long)s * _miniSize;
                    int n = (int)Math.Min(_miniSize, size - pos);
                    if (off + n > _miniStream.Length) throw new HwpException("한글 문서가 손상되었어요.");
                    Buffer.BlockCopy(_miniStream, (int)off, outp, (int)pos, n);
                    pos += n;
                    s = _miniFat[(int)s];
                }
                return outp;
            }

            /// <summary>"BodyText/Section0" 같은 경로의 스트림 내용. 없으면 null.</summary>
            public byte[] Read(string path)
            {
                uint cur = 0;
                foreach (var part in path.Split('/'))
                {
                    uint found = Find(_entries[(int)cur].Child, part, 0);
                    if (found == FreeSect) return null;
                    cur = found;
                }
                var e = _entries[(int)cur];
                if (e.Type != 2) return null;
                if (e.Size > MaxStreamBytes) throw new HwpException("문서가 너무 커서 읽지 못했어요.");
                return e.Size < _miniCutoff ? ReadMini(e.Start, e.Size) : ReadChain(e.Start, e.Size);
            }

            /// <summary>형제 트리(좌·우)를 돌며 이름이 같은 항목 찾기</summary>
            private uint Find(uint id, string name, int depth)
            {
                if (id == FreeSect || id >= _entries.Count || depth > 64) return FreeSect;
                var e = _entries[(int)id];
                if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return id;
                uint l = Find(e.Left, name, depth + 1);
                return l != FreeSect ? l : Find(e.Right, name, depth + 1);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using GongmunHelper.Data;
using Xunit;

namespace GongmunHelper.Automation.Tests
{
    /// <summary>
    /// 시험용 .hwp를 직접 만들어 읽는다 (개인 파일을 저장소에 넣지 않기 위해).
    /// 실제 문서 25개로는 개발 PC에서 gh-diag tables로 확인함.
    /// </summary>
    public class HwpReaderTests
    {
        private const int ParaHeader = 66, ParaText = 67, CtrlHeader = 71, ListHeader = 72, Table = 77;

        private static void Rec(MemoryStream ms, int tag, int level, byte[] data)
        {
            uint h = (uint)tag | ((uint)level << 10) | ((uint)data.Length << 20);
            ms.Write(BitConverter.GetBytes(h), 0, 4);
            ms.Write(data, 0, data.Length);
        }

        private static byte[] Text(string s) => Encoding.Unicode.GetBytes(s + "\r");

        private static byte[] Cell(int col, int row, int cs = 1, int rs = 1)
        {
            var b = new byte[8 + 8 + 16];
            BitConverter.GetBytes((short)1).CopyTo(b, 0);         // 문단 수
            BitConverter.GetBytes((ushort)col).CopyTo(b, 8);
            BitConverter.GetBytes((ushort)row).CopyTo(b, 10);
            BitConverter.GetBytes((ushort)cs).CopyTo(b, 12);
            BitConverter.GetBytes((ushort)rs).CopyTo(b, 14);
            return b;
        }

        /// <summary>2칸 × 3줄 표: 제목 줄 / 사람 2명, 첫 칸은 아래 두 줄이 합쳐진 부서</summary>
        private static byte[] Section()
        {
            var ms = new MemoryStream();
            Rec(ms, ParaHeader, 0, new byte[22]);
            Rec(ms, CtrlHeader, 1, BitConverter.GetBytes(('t' << 24) | ('b' << 16) | ('l' << 8) | ' ').Concat(new byte[40]).ToArray());
            var tbl = new byte[20];
            BitConverter.GetBytes((ushort)3).CopyTo(tbl, 4);   // 줄
            BitConverter.GetBytes((ushort)3).CopyTo(tbl, 6);   // 칸
            Rec(ms, Table, 2, tbl);
            void C(int c, int r, string t, int rs = 1)
            {
                Rec(ms, ListHeader, 2, Cell(c, r, 1, rs));
                Rec(ms, ParaHeader, 2, new byte[22]);
                Rec(ms, ParaText, 3, Encoding.Unicode.GetBytes(t + "\r"));
            }
            C(0, 0, "부서"); C(1, 0, "성명"); C(2, 0, "담당업무");
            C(0, 1, "교무부", rs: 2);
            // '홍' + 8글자짜리 조절 문자(필드 시작 등) + '길동' → 조절 문자는 빠져야 함
            C(1, 1, "홍" + "\u000B" + new string('\u0001', 6) + "\u000B" + "길동");
            C(2, 1, "안전교육, 교통안전");
            C(1, 2, "김철수"); C(2, 2, "학적");
            return ms.ToArray();
        }

        private static byte[] Deflate(byte[] b)
        {
            var ms = new MemoryStream();
            using (var z = new DeflateStream(ms, CompressionLevel.Optimal, true)) z.Write(b, 0, b.Length);
            return ms.ToArray();
        }

        /// <summary>
        /// 최소 OLE 복합 파일 (512바이트 섹터). 작은 스트림 기준(cutoff)을 0으로 두어 모든 스트림을 일반 섹터에 둔다.
        /// 섹터 0 = FAT, 1 = 디렉터리, 2~ = 스트림.
        /// </summary>
        private static byte[] Cfb(byte[] fileHeader, byte[] section)
        {
            const uint End = 0xFFFFFFFE, Free = 0xFFFFFFFF, FatSect = 0xFFFFFFFD;
            int Sectors(int n) => Math.Max(1, (n + 511) / 512);
            int hdrStart = 2, hdrN = Sectors(fileHeader.Length);
            int secStart = hdrStart + hdrN, secN = Sectors(section.Length);
            int total = secStart + secN;

            var f = new byte[512 * (total + 1)];
            new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(f, 0);
            BitConverter.GetBytes((ushort)0x3E).CopyTo(f, 0x18);
            BitConverter.GetBytes((ushort)3).CopyTo(f, 0x1A);
            BitConverter.GetBytes((ushort)0xFFFE).CopyTo(f, 0x1C);
            BitConverter.GetBytes((ushort)9).CopyTo(f, 0x1E);
            BitConverter.GetBytes((ushort)6).CopyTo(f, 0x20);
            BitConverter.GetBytes(1u).CopyTo(f, 0x2C);       // FAT 섹터 수
            BitConverter.GetBytes(1u).CopyTo(f, 0x30);       // 디렉터리 시작
            BitConverter.GetBytes(0u).CopyTo(f, 0x38);       // 작은 스트림 기준
            BitConverter.GetBytes(End).CopyTo(f, 0x3C);
            BitConverter.GetBytes(End).CopyTo(f, 0x44);
            for (int i = 0; i < 109; i++) BitConverter.GetBytes(i == 0 ? 0u : Free).CopyTo(f, 0x4C + i * 4);

            int Off(int s) => 512 * (s + 1);
            var fat = Enumerable.Repeat(Free, 128).ToArray();
            fat[0] = FatSect; fat[1] = End;
            void Chain(int start, int n) { for (int i = 0; i < n; i++) fat[start + i] = i == n - 1 ? End : (uint)(start + i + 1); }
            Chain(hdrStart, hdrN); Chain(secStart, secN);
            for (int i = 0; i < 128; i++) BitConverter.GetBytes(fat[i]).CopyTo(f, Off(0) + i * 4);

            void Dir(int idx, string name, byte type, uint left, uint right, uint child, uint start, int size)
            {
                int o = Off(1) + idx * 128;
                var nb = Encoding.Unicode.GetBytes(name);
                nb.CopyTo(f, o);
                BitConverter.GetBytes((ushort)(nb.Length + 2)).CopyTo(f, o + 64);
                f[o + 66] = type;
                BitConverter.GetBytes(left).CopyTo(f, o + 68);
                BitConverter.GetBytes(right).CopyTo(f, o + 72);
                BitConverter.GetBytes(child).CopyTo(f, o + 76);
                BitConverter.GetBytes(start).CopyTo(f, o + 116);
                BitConverter.GetBytes((uint)size).CopyTo(f, o + 120);
            }
            Dir(0, "Root Entry", 5, Free, Free, 1, End, 0);
            Dir(1, "FileHeader", 2, Free, 2, Free, (uint)hdrStart, fileHeader.Length);
            Dir(2, "BodyText", 1, Free, Free, 3, 0, 0);
            Dir(3, "Section0", 2, Free, Free, Free, (uint)secStart, section.Length);

            fileHeader.CopyTo(f, Off(hdrStart));
            section.CopyTo(f, Off(secStart));
            return f;
        }

        private static byte[] FileHeader(uint props)
        {
            var h = new byte[256];
            Encoding.ASCII.GetBytes("HWP Document File").CopyTo(h, 0);
            BitConverter.GetBytes(0x05010100u).CopyTo(h, 32);
            BitConverter.GetBytes(props).CopyTo(h, 36);
            return h;
        }

        [Fact]
        public void 압축된_hwp의_표를_읽고_합친칸을_채운다()
        {
            var tables = HwpReader.Tables(Cfb(FileHeader(1), Deflate(Section())));
            var t = Assert.Single(tables);
            Assert.Equal(3, t.Count);
            Assert.Equal(new[] { "부서", "성명", "담당업무" }, t[0]);
            Assert.Equal("홍길동", t[1][1]);           // 조절 문자 빠짐
            Assert.Equal("교무부", t[2][0]);           // 합친 칸 아래 줄

            var roster = RosterImporter.FromTables(tables, RosterKind.School);
            Assert.Equal(new[] { "홍길동", "김철수" }, roster.Rows.Select(r => r.Name));
            Assert.Equal("안전교육, 교통안전", roster.Rows[0].Duties);
            Assert.Equal("교무부", roster.Rows[1].Dept);
        }

        [Fact]
        public void 압축하지_않은_hwp도_읽는다()
        {
            Assert.Single(HwpReader.Tables(Cfb(FileHeader(0), Section())));
        }

        [Fact]
        public void 암호_배포용_문서는_쉬운말로_안내()
        {
            var ex = Assert.Throws<HwpReader.HwpException>(() => HwpReader.Tables(Cfb(FileHeader(1 | 4), Deflate(Section()))));
            Assert.Contains("배포용", ex.UserMessage);
            ex = Assert.Throws<HwpReader.HwpException>(() => HwpReader.Tables(Cfb(FileHeader(1 | 2), Deflate(Section()))));
            Assert.Contains("암호", ex.UserMessage);
        }

        [Fact]
        public void 한글_파일이_아니면_안내()
        {
            var ex = Assert.Throws<HwpReader.HwpException>(() => HwpReader.Tables(Encoding.UTF8.GetBytes(new string('x', 600))));
            Assert.Contains("한글", ex.UserMessage);
        }
    }
}

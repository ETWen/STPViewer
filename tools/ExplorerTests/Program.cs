using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using CADability;
using CADability.GeoObject;
using STPViewer.Explorer;
using Path = System.IO.Path;

// 直接傳 IStream，測試不需要在檔案總管註冊縮圖元件。
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string step = Path.Combine(dir.FullName, "test box.step");
            var project = Project.CreateSimpleProject();
            project.GetActiveModel().Add(Make3D.MakeBox(new(3, -5, 0), new(30, 0, 0), new(0, 40, 0), new(0, 0, 50)));
            new ExportStep().WriteToFile(step, project);
            CheckBitmap(File.ReadAllBytes(step), 128);
        }
        finally { dir.Delete(true); }

        byte[] ascii = Encoding.ASCII.GetBytes("solid part\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\n" +
            "vertex 24 0 0\nvertex 0 30 0\nendloop\nendfacet\nendsolid part\n");
        CheckBitmap(ascii, 256);
        CheckBitmap(ascii, 1024);
        var provider = new ThumbnailProvider();
        Expect<InvalidOperationException>(() => provider.GetThumbnail(64, out _, out _));
        var stream = SHCreateMemStream(ascii, (uint)ascii.Length);
        provider.Initialize(stream, 0);
        Expect<COMException>(() => provider.Initialize(stream, 0));
        Expect<InvalidOperationException>(() => provider.GetThumbnail(0, out _, out _));
        // binary STL 的 header 也可能以 solid 開頭。跨過一次串流讀取的 64 KiB。
        const int count = 1400;
        byte[] binary = new byte[84 + count * 50];
        "solid"u8.CopyTo(binary);
        BitConverter.TryWriteBytes(binary.AsSpan(80), count);
        for (int i = 0; i < count; i++)
        {
            int vertex = 84 + 50 * i + 12;
            BitConverter.TryWriteBytes(binary.AsSpan(vertex + 12), 10f);
            BitConverter.TryWriteBytes(binary.AsSpan(vertex + 28), 12f);
        }
        CheckBitmap(new ChunkedStream(binary, binary.Length), 64);
        Expect<EndOfStreamException>(() => CheckBitmap(new ChunkedStream(binary, binary.Length + 1), 64));
        Expect<InvalidDataException>(() => CheckBitmap("solid empty\nendsolid empty\n"u8.ToArray(), 64));
        Expect<InvalidDataException>(() => CheckBitmap("unknown format"u8.ToArray(), 64));
        Expect<InvalidDataException>(() => CheckBitmap(new ChunkedStream(ascii, 32 * 1024 * 1024 + 1), 64));
        byte[] header = new byte[65536];
        "ISO-10303-21;"u8.CopyTo(header);
        Expect<InvalidDataException>(() => CheckBitmap(new ChunkedStream(header, 4 * 1024 * 1024 + 1), 64));
        Console.WriteLine("STEP, ASCII/binary STL, stream handling, size limits and invalid input passed");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}");
    }

    private static void CheckBitmap(byte[] bytes, int size) =>
        CheckBitmap(SHCreateMemStream(bytes, (uint)bytes.Length), size);

    private static void CheckBitmap(IStream stream, int requested)
    {
        var provider = new ThumbnailProvider();
        provider.Initialize(stream, 0);
        provider.GetThumbnail((uint)requested, out nint handle, out uint alpha);
        int size = Math.Min(requested, 512);
        try
        {
            var image = Imaging.CreateBitmapSourceFromHBitmap(handle, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (alpha != 2 || image.PixelWidth != size || image.PixelHeight != size || image.Format.BitsPerPixel != 32)
                throw new Exception("Invalid thumbnail size or format");
            int[] pixels = new int[size * size];
            image.CopyPixels(pixels, size * 4, 0);
            if (!pixels.Any(p => p == 0) || !pixels.Any(p => (uint)p >> 24 == 255))
                throw new Exception("Expected a visible model and a transparent background");
        }
        finally { DeleteObject(handle); }
    }

    // 以分段讀取模擬短讀，亦可宣告不同長度來測試截斷或過大檔案。
    private sealed class ChunkedStream(byte[] data, long length) : IStream
    {
        private int _position;

        public void Stat(out STATSTG stat, int flags) => stat = new() { cbSize = length };
        public void Seek(long move, int origin, nint pos)
        {
            if (move != 0 || origin != 0) throw new NotSupportedException();
            _position = 0;
        }
        public void Read(byte[] buffer, int count, nint bytesRead)
        {
            int read = Math.Min(Math.Min(997, count), data.Length - _position);
            Array.Copy(data, _position, buffer, 0, read);
            _position += read;
            Marshal.WriteInt32(bytesRead, read);
        }
        public void Write(byte[] buffer, int count, nint written) => throw new NotSupportedException();
        public void SetSize(long size) => throw new NotSupportedException();
        public void CopyTo(IStream target, long count, nint read, nint written) => throw new NotSupportedException();
        public void Commit(int flags) => throw new NotSupportedException();
        public void Revert() => throw new NotSupportedException();
        public void LockRegion(long offset, long count, int type) => throw new NotSupportedException();
        public void UnlockRegion(long offset, long count, int type) => throw new NotSupportedException();
        public void Clone(out IStream stream) => throw new NotSupportedException();
    }

    [DllImport("shlwapi.dll")]
    [return: MarshalAs(UnmanagedType.Interface)]
    private static extern IStream SHCreateMemStream(byte[] data, uint length);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);
}

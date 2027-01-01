using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using STPViewer.Services;

namespace STPViewer.Explorer;

[ComVisible(true), Guid("B824B49D-22AC-4161-AC8A-9916E8FA3F7F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IInitializeWithStream
{
    void Initialize(IStream stream, uint mode);
}

[ComVisible(true), Guid("E357FCCD-A995-4576-B01F-234630154E96"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IThumbnailProvider
{
    void GetThumbnail(uint size, out nint bitmap, out uint alphaType);
}

// 讓 Windows 維持預設的縮圖程序隔離。只讀傳入的串流，不接收或重開原檔路徑。
[ComVisible(true), Guid("37A63424-79E6-4DCE-8C70-73E08289C4D8"), ClassInterface(ClassInterfaceType.None)]
public sealed class ThumbnailProvider : IInitializeWithStream, IThumbnailProvider
{
    private IStream? _stream;
    private static readonly object ImportLock = new();

    public void Initialize(IStream stream, uint mode)
    {
        if (_stream is not null) throw new COMException(null, unchecked((int)0x800704DF)); // ERROR_ALREADY_INITIALIZED
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    public void GetThumbnail(uint size, out nint bitmap, out uint alphaType)
    {
        bitmap = 0;
        alphaType = 0;
        if (_stream is null || size == 0) throw new InvalidOperationException();
        // CADability 跨匯入會共用狀態。失敗讓 COM 回傳 HRESULT，交由檔案總管顯示圖示。
        lock (ImportLock)
        {
            var root = Import(_stream);
            bitmap = ThumbnailRenderer.Render(root, (int)Math.Min(size, 512u));
            alphaType = 2; // WTSAT_ARGB
        }
    }

    private static ImportedNode Import(IStream source)
    {
        source.Stat(out var stat, 1); // STATFLAG_NONAME
        if (stat.cbSize is <= 0 or > 32 * 1024 * 1024) throw new InvalidDataException();
        source.Seek(0, 0, IntPtr.Zero);
        var buffer = new byte[Math.Min(stat.cbSize, 65536)];
        ReadFully(source, buffer, buffer.Length);
        bool binaryStl = buffer.Length >= 84 && 84L + 50L * BitConverter.ToUInt32(buffer, 80) == stat.cbSize;
        string header = Encoding.ASCII.GetString(buffer, 0, Math.Min(512, buffer.Length));
        bool step = !binaryStl && header.Contains("ISO-10303-21;", StringComparison.OrdinalIgnoreCase);
        if (step && stat.cbSize > 4 * 1024 * 1024) throw new InvalidDataException();
        if (!step && !binaryStl && !header.Contains("solid", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();

        // CADability 只接受檔名。低完整性縮圖程序可寫 LocalAppDataLow，檔名不取自輸入。
        var low = new Guid("A520A1A4-1780-4FF6-BD18-167343C5AF16"); // FOLDERID_LocalAppDataLow
        SHGetKnownFolderPath(ref low, 0x8000, 0, out string dir); // KF_FLAG_CREATE
        string temp = Path.Combine(dir, Path.GetRandomFileName() + (step ? ".stp" : ".stl"));
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                file.Write(buffer);
                long remaining = stat.cbSize - buffer.Length;
                while (remaining > 0)
                {
                    int count = (int)Math.Min(buffer.Length, remaining);
                    ReadFully(source, buffer, count);
                    file.Write(buffer, 0, count);
                    remaining -= count;
                }
            }
            return new StepImportService().Import(temp).Root;
        }
        finally { File.Delete(temp); }
    }

    private static void ReadFully(IStream source, byte[] buffer, int count)
    {
        nint bytesRead = Marshal.AllocCoTaskMem(sizeof(int));
        try
        {
            // IStream.Read 沒有 offset 參數，只有短讀時才需要第二個緩衝區。
            byte[] target = buffer;
            int offset = 0;
            while (offset < count)
            {
                source.Read(target, count - offset, bytesRead);
                int read = Marshal.ReadInt32(bytesRead);
                if (read <= 0 || read > count - offset) throw new EndOfStreamException();
                if (offset > 0) Buffer.BlockCopy(target, 0, buffer, offset, read);
                offset += read;
                if (offset < count && target == buffer) target = new byte[count - offset];
            }
        }
        finally { Marshal.FreeCoTaskMem(bytesRead); }
    }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetKnownFolderPath(ref Guid folder, uint flags, nint token,
        [MarshalAs(UnmanagedType.LPWStr)] out string path);
}

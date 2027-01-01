using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Media3D;
using STPViewer.Services;

namespace STPViewer.Explorer;

// 縮圖程序沒有 WPF 視窗。以正交投影和深度緩衝繪製，避免依賴桌面、GPU 或訊息迴圈。
internal static class ThumbnailRenderer
{
    private static IEnumerable<MeshGeometry3D> Meshes(ImportedNode node)
    {
        foreach (var face in node.Faces) yield return face.Mesh;
        foreach (var child in node.Children)
            foreach (var mesh in Meshes(child)) yield return mesh;
    }

    public static nint Render(ImportedNode root, int size)
    {
        var b = root.Bounds;
        if (b.IsEmpty || root.TriangleCount == 0) throw new InvalidDataException();
        var center = b.Location + new Vector3D(b.SizeX, b.SizeY, b.SizeZ) / 2;
        var eye = new Vector3D(1, -1.4, 1);
        eye.Normalize();
        var right = Vector3D.CrossProduct(new Vector3D(0, 0, 1), eye);
        right.Normalize();
        var down = Vector3D.CrossProduct(right, eye);
        double Extent(Vector3D axis) => Math.Abs(axis.X) * b.SizeX + Math.Abs(axis.Y) * b.SizeY + Math.Abs(axis.Z) * b.SizeZ;
        double scale = size * 0.94 / Math.Max(Extent(right), Extent(down));
        if (!double.IsFinite(scale) || scale <= 0) throw new InvalidDataException();
        Point3D Project(Point3D p)
        {
            var d = (p - center) * scale;
            return new Point3D(size * 0.5 + Vector3D.DotProduct(d, right),
                size * 0.5 + Vector3D.DotProduct(d, down), Vector3D.DotProduct(d, eye));
        }

        int[] pixels = new int[size * size];
        double[] depths = new double[pixels.Length];
        Array.Fill(depths, double.NegativeInfinity);
        // 限制大量重疊三角形的繪製成本。
        long budget = 40_000_000;
        foreach (var mesh in Meshes(root))
        {
            var indices = mesh.TriangleIndices;
            var positions = mesh.Positions;
            for (int i = 0; i + 2 < indices.Count; i += 3)
            {
                var a = Project(positions[indices[i]]);
                var u = Project(positions[indices[i + 1]]) - a;
                var v = Project(positions[indices[i + 2]]) - a;
                var normal = Vector3D.CrossProduct(u, v);
                double det = normal.Z;
                if (!double.IsFinite(det) || Math.Abs(det) < 1e-9) continue;
                // STL 面序可能不一致，法線統一朝向觀察者。
                normal.Normalize();
                double light = Math.Clamp(Math.Sign(det) * (-0.4 * normal.X - 0.65 * normal.Y + 0.64 * normal.Z), 0, 1);
                int color = unchecked((int)0xff000000) | ((int)(35 + 120 * light) << 16)
                    | ((int)(76 + 125 * light) << 8) | (int)(115 + 120 * light);
                int Min(double x, double y, double z) => Math.Max(0, (int)Math.Floor(x + Math.Min(0, Math.Min(y, z))));
                int Max(double x, double y, double z) => Math.Min(size - 1, (int)Math.Ceiling(x + Math.Max(0, Math.Max(y, z))));
                int x0 = Min(a.X, u.X, v.X), x1 = Max(a.X, u.X, v.X);
                int y0 = Min(a.Y, u.Y, v.Y), y1 = Max(a.Y, u.Y, v.Y);
                budget -= (long)(x1 - x0 + 1) * (y1 - y0 + 1);
                if (budget < 0) throw new InvalidDataException();
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    double dx = x + 0.5 - a.X, dy = y + 0.5 - a.Y;
                    double s = (dx * v.Y - dy * v.X) / det, t = (dy * u.X - dx * u.Y) / det;
                    if (s < 0 || t < 0 || s + t > 1) continue;
                    double z = a.Z + s * u.Z + t * v.Z;
                    int index = y * size + x;
                    if (z <= depths[index]) continue;
                    depths[index] = z;
                    pixels[index] = color;
                }
            }
        }
        if (!pixels.Any(p => p != 0)) throw new InvalidDataException();

        // Shell 接手 HBITMAP。負高度表示第一列在上，透明背景的 BGRA 初值為零。
        var info = new BitmapInfoHeader { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
        nint handle = CreateDIBSection(0, ref info, 0, out nint bits, 0, 0);
        if (handle == 0) throw new Win32Exception();
        try
        {
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            return handle;
        }
        catch
        {
            DeleteObject(handle);
            throw;
        }
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader info, uint usage,
        out nint bits, nint section, uint offset);
}

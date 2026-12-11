namespace ClassroomBroadcast.Media;

/// <summary>BGRA 與 NV12 互轉（BT.601 有限範圍，教師端與學生端使用同一組公式，顏色可還原）。</summary>
public static unsafe class Yuv
{
    public static int Nv12Size(int w, int h) => w * h * 3 / 2;

    public static void BgraToNv12(IntPtr bgra, int stride, int w, int h, byte[] nv12)
    {
        fixed (byte* dst = nv12)
        {
            byte* yPlane = dst, uvPlane = dst + w * h;
            byte* src = (byte*)bgra;
            Parallel.For(0, h / 2, j =>
            {
                for (int dy = 0; dy < 2; dy++)
                {
                    int y = j * 2 + dy;
                    byte* s = src + (long)y * stride;
                    byte* yd = yPlane + (long)y * w;
                    for (int x = 0; x < w; x++, s += 4)
                        yd[x] = (byte)(((66 * s[2] + 129 * s[1] + 25 * s[0] + 128) >> 8) + 16);
                }
                byte* s0 = src + (long)(j * 2) * stride, s1 = s0 + stride;
                byte* uv = uvPlane + (long)j * w;
                for (int x = 0; x < w; x += 2)
                {
                    int o = x * 4;
                    int b = (s0[o] + s0[o + 4] + s1[o] + s1[o + 4]) >> 2;
                    int g = (s0[o + 1] + s0[o + 5] + s1[o + 1] + s1[o + 5]) >> 2;
                    int r = (s0[o + 2] + s0[o + 6] + s1[o + 2] + s1[o + 6]) >> 2;
                    uv[x] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                    uv[x + 1] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
                }
            });
        }
    }

    /// <summary>NV12（yStride 為每列位元組數，uvOffset 為 UV 平面起點）轉 BGRA。</summary>
    public static void Nv12ToBgra(byte* src, int yStride, int uvOffset, int w, int h, IntPtr dst, int dstStride)
    {
        byte* d0 = (byte*)dst;
        Parallel.For(0, h, y =>
        {
            byte* yr = src + (long)y * yStride;
            byte* uvr = src + uvOffset + (long)(y / 2) * yStride;
            byte* d = d0 + (long)y * dstStride;
            for (int x = 0; x < w; x++, d += 4)
            {
                int c = 298 * (yr[x] - 16);
                int u = uvr[x & ~1] - 128, v = uvr[(x & ~1) + 1] - 128;
                d[0] = Clip((c + 516 * u + 128) >> 8);
                d[1] = Clip((c - 100 * u - 208 * v + 128) >> 8);
                d[2] = Clip((c + 409 * v + 128) >> 8);
                d[3] = 255;
            }
        });
    }

    static byte Clip(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}

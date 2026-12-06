namespace Sunrise.Rendering;

/// <summary>
/// CPU BGRA -> NV12 conversion (BT.709, limited range, 2x2 averaged chroma) in 16.16 fixed point.
/// Runs inside the parallel export workers, so it scales across all cores.
/// </summary>
internal static unsafe class Nv12
{
    // full-range RGB (0..255) -> limited-range BT.709, coefficients * 65536
    const int YR = 11966, YG = 40254, YB = 4064;            // 0.2126, 0.7152, 0.0722 * 219/255
    const int UR = -6597, UG = -22187, UB = 28784;          // -0.1146, -0.3854, 0.5 * 224/255
    const int VR = 28784, VG = -26148, VB = -2636;          // 0.5, -0.4542, -0.0458 * 224/255

    public static int FrameBytes(int w, int h) => w * h * 3 / 2;

    // limited-range BT.709 YUV -> full-range RGB, * 65536
    const int CY = 76284, CRV = 117489, CGU = -13954, CGV = -34918, CBU = 138438;

    static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    /// <summary>NV12 (BT.709 limited) -> opaque BGRA.</summary>
    public static void ToBgra(byte* src, int w, int h, byte* dst, int stride)
    {
        byte* uvPlane = src + (long)w * h;
        for (int y = 0; y < h; y++)
        {
            byte* yRow = src + (long)y * w;
            byte* uv = uvPlane + (long)(y >> 1) * w;
            byte* o = dst + (long)y * stride;
            for (int x = 0; x < w; x += 2)
            {
                int u = uv[0] - 128, v = uv[1] - 128;
                int rAdd = CRV * v + 32768, gAdd = CGU * u + CGV * v + 32768, bAdd = CBU * u + 32768;

                int l = CY * (yRow[0] - 16);
                o[0] = Clamp((l + bAdd) >> 16); o[1] = Clamp((l + gAdd) >> 16); o[2] = Clamp((l + rAdd) >> 16); o[3] = 255;
                l = CY * (yRow[1] - 16);
                o[4] = Clamp((l + bAdd) >> 16); o[5] = Clamp((l + gAdd) >> 16); o[6] = Clamp((l + rAdd) >> 16); o[7] = 255;

                yRow += 2; uv += 2; o += 8;
            }
        }
    }

    public static void FromBgra(byte* src, int stride, int w, int h, byte* dst)
    {
        byte* uvPlane = dst + (long)w * h;
        for (int y = 0; y < h; y += 2)
        {
            byte* r0 = src + (long)y * stride;
            byte* r1 = r0 + stride;
            byte* y0 = dst + (long)y * w;
            byte* y1 = y0 + w;
            byte* uv = uvPlane + (long)(y / 2) * w;
            for (int x = 0; x < w; x += 2)
            {
                int b00 = r0[0], g00 = r0[1], r00 = r0[2];
                int b01 = r0[4], g01 = r0[5], r01 = r0[6];
                int b10 = r1[0], g10 = r1[1], r10 = r1[2];
                int b11 = r1[4], g11 = r1[5], r11 = r1[6];

                y0[0] = (byte)(((YR * r00 + YG * g00 + YB * b00 + 32768) >> 16) + 16);
                y0[1] = (byte)(((YR * r01 + YG * g01 + YB * b01 + 32768) >> 16) + 16);
                y1[0] = (byte)(((YR * r10 + YG * g10 + YB * b10 + 32768) >> 16) + 16);
                y1[1] = (byte)(((YR * r11 + YG * g11 + YB * b11 + 32768) >> 16) + 16);

                int rs = r00 + r01 + r10 + r11, gs = g00 + g01 + g10 + g11, bs = b00 + b01 + b10 + b11; // 4x sums
                uv[0] = (byte)(((UR * rs + UG * gs + UB * bs + 131072) >> 18) + 128);
                uv[1] = (byte)(((VR * rs + VG * gs + VB * bs + 131072) >> 18) + 128);

                r0 += 8; r1 += 8; y0 += 2; y1 += 2; uv += 2;
            }
        }
    }
}

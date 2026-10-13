using UnityEngine;

namespace AICore;

public static class LanczosResize
{
    private const int A = 3;
    private const double EPSILON = .0000125f;
    private static readonly Func<double, double> Clean = t => Math.Abs(t) < EPSILON ? (double)0.0f : (double)t;
    private static readonly Func<double, double> Sinc = x =>
    {
        x *= Math.PI;
        return x is < (double)0.01f and > (double)-0.01f ? 1.0f + (x * x * ((-1.0f / 6.0f) + (x * x * 1.0f / 120.0f))) : Math.Sin(x) / x;
    };
    private static readonly Func<double, int, double> LanczosFilter = (t, a) => Math.Abs(t) < a ? Clean(Sinc(Math.Abs(t)) * Sinc(Math.Abs(t) / a)) : 0.0;

    public static Texture2D? DownsampleImage(Texture2D image, double divisor)
    {
        if (image == null) return null;
        if (image.width <= 0) return null;
        if (image.height <= 0) return null;

        LogTool.Debug($"Downsampling image with original dimensions: {image.width}x{image.height}, divisor: {divisor}");

        Color[] oldPixels = image.GetPixels();
        uint oldColCnt = (uint)image.width;
        uint oldRowCnt = (uint)image.height;
        double divColCnt = oldColCnt / divisor;
        double divRowCnt = oldRowCnt / divisor;

        if (divColCnt > uint.MaxValue) return null;
        if (divRowCnt > uint.MaxValue) return null;

        uint newColCnt = (uint)Math.Floor(divColCnt);
        uint newRowCnt = (uint)Math.Floor(divRowCnt);

        if (newRowCnt <= A + 1) return null;
        if (newColCnt <= A + 1) return null;

        LogTool.Debug($"Calculated new dimensions: {newColCnt}x{newRowCnt}");

        Texture2D newImage = new((int)newColCnt, (int)newRowCnt);
        Color[] newPixels = new Color[(int)newColCnt * (int)newRowCnt];

        _ = Parallel.For(A + 1, newRowCnt - A - 1, row =>
        {
            for (uint col = A + 1; col < newColCnt - A - 1; col++)
            {
                //Find row and col in terms of image coord
                double y = row * divisor;
                double x = col * divisor;
                double x1 = Math.Floor(x);
                double y1 = Math.Floor(y);

                //Note that x2-x1 = 1 & y2 - y1 = 1
                Color newPixel = new(0, 0, 0, 1);

                for (uint i = (uint)x1 - A + 1; i <= (uint)x1 + A; i++)
                    for (uint j = (uint)y1 - A + 1; j < (uint)y1 + A; j++)
                    {
                        if (i >= oldColCnt) continue;
                        if (j >= oldRowCnt) continue;

                        double lanczosFactorX = LanczosFilter(x - i, A);
                        double lanczosFactorY = LanczosFilter(y - j, A);
                        double lanczosFactor = lanczosFactorX * lanczosFactorY;

                        uint oldPixelIndex = (j * oldColCnt) + i;
                        newPixel.r += oldPixels[oldPixelIndex].r * (float)lanczosFactor;
                        newPixel.g += oldPixels[oldPixelIndex].g * (float)lanczosFactor;
                        newPixel.b += oldPixels[oldPixelIndex].b * (float)lanczosFactor;
                    }

                newPixels[(row * newColCnt) + col] = newPixel;
            }
        });

        newImage.SetPixels(newPixels);
        newImage.Apply();
        return newImage;
    }
}

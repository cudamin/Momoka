using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Momoka.Emby;

/// <summary>真正的分离式高斯卷积，不用盒式近似。背景是不透明BGRA，保留输入alpha。</summary>
public static class GaussianBackdrop
{
    // 1280宽原料上sigma12足以柔化文字背后的细节，同时保留构图；不随窗口裁切重算。
    // 整宽轮播的扩边与整图模糊使用同一档强度。
    public const int Sigma = 12;

    /// <summary>
    /// 详情页背景图模糊拉满时的 sigma（设置里那一行拖到 100）。
    /// <para>
    /// 24 是 12 的两倍：12 还留得住「这是哪部片子」的构图，24 连人和景都糊成色块 —— 用户要的「拉到最模糊」
    /// 就是这一档。再往上（40 出头）只剩一团匀色，屏幕上已经看不出还模糊过一次，只是多等一次卷积。
    /// </para>
    /// </summary>
    public const int MaxSigma = 24;

    /// <summary>
    /// 设置里那一档强度（0..1）换算成 sigma：0 是「不加模糊」（返回 0，<see cref="Apply"/> 直接返回原图），
    /// 1 是 <see cref="MaxSigma"/>，中间线性。非有限值按 0 算 —— 与另外两条滑块的兜底一致。
    /// </summary>
    public static int SigmaFor(double strength)
    {
        var share = double.IsFinite(strength) ? Math.Clamp(strength, 0, 1) : 0;
        return (int)Math.Round(MaxSigma * share);
    }

    /// <summary>按归一化 exp(-x²/(2σ²)) 核先横再纵卷积，3σ外截断，边缘夹取防止黑圈。</summary>
    public static void Apply(byte[] pixels, int width, int height, double sigma, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length != checked(width * height * 4)) throw new ArgumentException("像素数与尺寸不一致。", nameof(pixels));
        token.ThrowIfCancellationRequested();
        if (sigma <= 0) return;
        if (!double.IsFinite(sigma) || sigma > 128) throw new ArgumentOutOfRangeException(nameof(sigma));

        var result = ConvolveLeft(pixels, width, height, width, sigma, token);
        // 两趟都成功才写回。取消、失败不会留下半幅图，输入 alpha 不参加卷积。
        token.ThrowIfCancellationRequested();
        for (int i = 0, j = 0; i < pixels.Length; i += 4, j += 3)
        {
            pixels[i] = result[j];
            pixels[i + 1] = result[j + 1];
            pixels[i + 2] = result[j + 2];
        }
    }

    // 每档最多保留一块工作区，最大一块 4 MiB。更大的图片照常处理但不保留临时数组。
    private static readonly ArrayPool<float> Scratch = ArrayPool<float>.Create(1024 * 1024, 1);

    /// <summary>从完整 BGRA 图取样，仅计算左侧需要写回的列。返回紧排 BGR，仍可读右侧完整 3σ 边界。</summary>
    internal static byte[] ApplyLeft(byte[] pixels, int width, int height, int columns, double sigma, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, width);
        if (pixels.Length != checked(width * height * 4)) throw new ArgumentException("像素数与尺寸不一致。", nameof(pixels));
        if (!double.IsFinite(sigma) || sigma is <= 0 or > 128) throw new ArgumentOutOfRangeException(nameof(sigma));
        token.ThrowIfCancellationRequested();
        return ConvolveLeft(pixels, width, height, columns, sigma, token);
    }

    private static byte[] ConvolveLeft(byte[] pixels, int width, int height, int columns, double sigma, CancellationToken token)
    {
        // 与SciPy v1.16.3 ndimage/_filters.py 的_gaussian_kernel1d(order=0)同一核定义，
        // 但本背景专用实现取3σ截断和nearest边缘，不改变图片尺寸。
        var radius = (int)Math.Ceiling(sigma * 3);
        var kernel = new double[radius * 2 + 1];
        double total = 0;
        for (var i = -radius; i <= radius; i++)
        {
            var weight = Math.Exp(-0.5 * i * i / (sigma * sigma));
            kernel[i + radius] = weight;
            total += weight;
        }
        for (var i = 0; i < kernel.Length; i++) kernel[i] /= total;

        int lanes = Vector<float>.Count;
        int block = 2 * lanes;
        int size = checked(columns * 3);
        // 只有最后一行末尾需要补位。纵向的末个向量可以读到下一行，越过本行的分量不写出。
        int stride = size;
        int padded = checked((size + block - 1) / block * block);
        int length = checked(stride * (height - 1) + padded);
        var temp = Scratch.Rent(length);
        try
        {
            var result = GC.AllocateUninitializedArray<byte>(checked(size * height));
            var rows = new int[height + radius * 2];
            for (int i = 0; i < rows.Length; i++) rows[i] = Math.Clamp(i - radius, 0, height - 1) * stride;

            // 避免首屏卷积在分层编译的快速版本上跑完整幅图。只为三个内层循环提前优化。
            [MethodImpl(MethodImplOptions.AggressiveOptimization)]
            void Horizontal(int y, float[] row)
            {
                for (int i = 0; i < columns + 2 * radius; i++)
                {
                    int pixel = (y * width + Math.Clamp(i - radius, 0, width - 1)) * 4;
                    row[i * 3] = pixels[pixel];
                    row[i * 3 + 1] = pixels[pixel + 1];
                    row[i * 3 + 2] = pixels[pixel + 2];
                }
                Convolve(row, y, true);
            }

            // 相邻通道独立累加，按原顺序使用同一组 double 权重。横向结果只在两趟之间舍入到 float。
            // 横向并行时不能越过本行写入。纵向按预先夹取的行偏移读取。
            [MethodImpl(MethodImplOptions.AggressiveOptimization)]
            void Convolve(float[] source, int y, bool horizontal)
            {
                for (int j = 0; j < stride; j += block)
                {
                    var a = Vector<double>.Zero;
                    var b = Vector<double>.Zero;
                    var c = Vector<double>.Zero;
                    var d = Vector<double>.Zero;
                    for (int k = 0; k < kernel.Length; k++)
                    {
                        int pos = (horizontal ? k * 3 : rows[y + k]) + j;
                        var weight = new Vector<double>(kernel[k]);
                        Vector.Widen(new Vector<float>(source, pos), out var v0, out var v1);
                        Vector.Widen(new Vector<float>(source, pos + lanes), out var v2, out var v3);
                        a += v0 * weight;
                        b += v1 * weight;
                        c += v2 * weight;
                        d += v3 * weight;
                    }
                    if (horizontal)
                    {
                        var low = Vector.Narrow(a, b);
                        var high = Vector.Narrow(c, d);
                        if (j + block <= size)
                        {
                            low.CopyTo(temp, y * stride + j);
                            high.CopyTo(temp, y * stride + j + lanes);
                        }
                        else
                        {
                            for (int i = 0; i < size - j; i++)
                                temp[y * stride + j + i] = i < lanes ? low[i] : high[i - lanes];
                        }
                    }
                    else
                    {
                        Store(a, j);
                        Store(b, j + Vector<double>.Count);
                        Store(c, j + lanes);
                        Store(d, j + lanes + Vector<double>.Count);
                    }
                }
                [MethodImpl(MethodImplOptions.AggressiveOptimization)]
                void Store(Vector<double> value, int j)
                {
                    value = Vector.Round(value);
                    for (int i = 0; i < Vector<double>.Count && j + i < size; i++)
                        result[y * size + j + i] = (byte)Math.Clamp(value[i], 0, 255);
                }
            }

            int rowSize = checked(padded + 6 * radius);
            if (columns * height < 64 * 64)
            {
                var row = new float[rowSize];
                for (int y = 0; y < height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    Horizontal(y, row);
                }
                for (int y = 0; y < height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    Convolve(temp, y, false);
                }
            }
            else
            {
                var options = new ParallelOptions { CancellationToken = token };
                Parallel.For(0, height, options, () => new float[rowSize], (y, _, row) =>
                {
                    Horizontal(y, row);
                    return row;
                }, _ => { });
                Parallel.For(0, height, options, y => Convolve(temp, y, false));
            }
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            Scratch.Return(temp, clearArray: true);
        }
    }
}

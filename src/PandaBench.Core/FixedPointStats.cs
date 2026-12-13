using System.Numerics;

namespace PandaBench.Core;

public sealed record DescriptiveStatsSummary(
    int Count,
    long MinBps,
    long MaxBps,
    long MeanBps,
    long MedianBps,
    long SampleStdDevBps,
    long SemBps);

/// <summary>
/// Deterministic integer and fixed-point statistical primitives in 4-decimal basis points
/// (<c>1.0000 = 10000</c>), matching Lean 4 <c>ModelBench.FixedPoint</c> and
/// <c>ModelBench.Statistics</c> bit-for-bit.
/// </summary>
public static class FixedPointStats
{
    public const int BpsScale = 10_000;

    public static long ClampInt(long x, long lo, long hi) => Math.Min(hi, Math.Max(lo, x));

    public static Int128 ClampInt(Int128 x, Int128 lo, Int128 hi) => Int128.Min(hi, Int128.Max(lo, x));

    public static BigInteger ClampInt(BigInteger x, BigInteger lo, BigInteger hi) => BigInteger.Min(hi, BigInteger.Max(lo, x));

    public static long Clamp01Bps(long x) => ClampInt(x, 0L, BpsScale);

    public static Int128 Clamp01Bps(Int128 x) => ClampInt(x, 0, BpsScale);

    public static BigInteger Clamp01Bps(BigInteger x) => ClampInt(x, BigInteger.Zero, BpsScale);

    public static long ClampSignedBps(long x) => ClampInt(x, -BpsScale, BpsScale);

    public static Int128 ClampSignedBps(Int128 x) => ClampInt(x, -BpsScale, BpsScale);

    public static BigInteger ClampSignedBps(BigInteger x) => ClampInt(x, -BpsScale, BpsScale);

    /// <summary>
    /// Exact Banker's Rounding (<c>MidpointRounding.ToEven</c>) of <paramref name="num"/> / <paramref name="den"/>.
    /// Returns <c>0</c> when <paramref name="den"/> is <c>0</c>.
    /// </summary>
    public static BigInteger RoundDivToEven(BigInteger num, BigInteger den)
    {
        if (den.IsZero)
        {
            return BigInteger.Zero;
        }

        if (den.Sign < 0)
        {
            num = -num;
            den = -den;
        }

        var absNum = BigInteger.Abs(num);
        var q = BigInteger.DivRem(absNum, den, out var r);
        var twiceR = r << 1;
        var cmp = twiceR.CompareTo(den);
        var mag = cmp < 0
            ? q
            : cmp > 0
                ? q + 1
                : q.IsEven
                    ? q
                    : q + 1;

        return num.Sign < 0 ? -mag : mag;
    }

    public static long RoundDivToEven(long num, long den)
    {
        if (den == 0)
        {
            return 0L;
        }

        return (long)RoundDivToEven((BigInteger)num, (BigInteger)den);
    }

    public static Int128 RoundDivToEven(Int128 num, Int128 den)
    {
        if (den == 0)
        {
            return 0;
        }

        return (Int128)RoundDivToEven((BigInteger)num, (BigInteger)den);
    }

    /// <summary>
    /// Exact floor integer square root satisfying <c>s*s &lt;= n &lt; (s+1)*(s+1)</c>
    /// via Newton-Raphson with exact post-condition verification. Returns <c>0</c> for <c>n &lt;= 0</c>.
    /// </summary>
    public static BigInteger IsqrtFloor(BigInteger n)
    {
        if (n <= 0)
        {
            return BigInteger.Zero;
        }

        if (n < 4)
        {
            return BigInteger.One;
        }

        var bitLen = n.GetBitLength();
        var shift = checked((int)((bitLen + 1) / 2));
        var x = BigInteger.One << shift;
        var y = (x + n / x) >> 1;
        while (y < x)
        {
            x = y;
            y = (x + n / x) >> 1;
        }

        while (x * x > n)
        {
            x--;
        }

        while ((x + 1) * (x + 1) <= n)
        {
            x++;
        }

        return x;
    }

    public static long IsqrtFloor(long n) => n <= 0 ? 0L : (long)IsqrtFloor((BigInteger)n);

    /// <summary>Exact binomial coefficient <c>C(n, k)</c> using falling products.</summary>
    public static BigInteger Binom(int n, int k)
    {
        if (n < 0 || k < 0 || k > n)
        {
            return BigInteger.Zero;
        }

        var kPrime = Math.Min(k, n - k);
        var acc = BigInteger.One;
        for (var i = 0; i < kPrime; i++)
        {
            acc = acc * (n - i) / (i + 1);
        }

        return acc;
    }

    /// <summary>Exact power of two <c>2^n</c>.</summary>
    public static BigInteger Pow2(int n) => n <= 0 ? BigInteger.One : BigInteger.One << n;

    /// <summary>
    /// Computes exact descriptive statistics over clamped <c>[0, 10000]</c> observations,
    /// using Lean's exact <c>N^2 * (N - 1)</c> sample variance denominator and <c>N^3 * (N - 1)</c> SEM denominator.
    /// </summary>
    public static DescriptiveStatsSummary Summarize(IReadOnlyList<long>? valuesBps)
    {
        if (valuesBps is null || valuesBps.Count == 0)
        {
            return new DescriptiveStatsSummary(0, 0, 0, 0, 0, 0, 0);
        }

        var n = valuesBps.Count;
        var clamped = new long[n];
        var sum = BigInteger.Zero;
        var minV = long.MaxValue;
        var maxV = long.MinValue;

        for (var i = 0; i < n; i++)
        {
            var c = Clamp01Bps(valuesBps[i]);
            clamped[i] = c;
            sum += c;
            if (c < minV)
            {
                minV = c;
            }

            if (c > maxV)
            {
                maxV = c;
            }
        }

        var meanV = (long)RoundDivToEven(sum, n);
        Array.Sort(clamped);
        var medV = (n % 2 == 1)
            ? clamped[n / 2]
            : (long)RoundDivToEven((BigInteger)clamped[n / 2 - 1] + clamped[n / 2], 2);

        long sdV = 0;
        long semV = 0;
        if (n > 1)
        {
            var nBig = (BigInteger)n;
            var varNum = BigInteger.Zero;
            for (var i = 0; i < n; i++)
            {
                var diff = nBig * clamped[i] - sum;
                varNum += diff * diff;
            }

            var varDen = nBig * nBig * (nBig - 1);
            var semDen = varDen * nBig;
            sdV = (long)IsqrtFloor(BigInteger.Abs(RoundDivToEven(varNum, varDen)));
            semV = (long)IsqrtFloor(BigInteger.Abs(RoundDivToEven(varNum, semDen)));
        }

        return new DescriptiveStatsSummary(n, minV, maxV, meanV, medV, sdV, semV);
    }

    /// <summary>
    /// Exact Wilson 95% binomial confidence interval (<c>z = 1.96 = 49/25</c>) in <c>[0, 10000]</c> bps.
    /// </summary>
    public static (long LowerBps, long UpperBps) Wilson95Bps(int successes, int trials)
    {
        if (trials <= 0)
        {
            return (0L, 0L);
        }

        BigInteger n = trials;
        BigInteger k = Math.Clamp(successes, 0, trials);
        var d = n * (1250 * n + 4802);
        var tCenter = n * BpsScale * (1250 * k + 2401);
        var radArg = new BigInteger(100_000_000) * 2401 * (2500 * n * k * (n - k) + 2401 * n * n);
        var r = IsqrtFloor(radArg);
        var lo = (long)Clamp01Bps(RoundDivToEven(tCenter - r, d));
        var hi = (long)Clamp01Bps(RoundDivToEven(tCenter + r, d));
        return (lo, hi);
    }

    /// <summary>
    /// Unbiased <c>pass@k</c> estimator <c>1 - C(n - c, k) / C(n, k)</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long PassAtKBps(int n, int c, int k)
    {
        if (n <= 0 || k <= 0 || k > n)
        {
            return 0L;
        }

        var cPrime = Math.Clamp(c, 0, n);
        var prodTotal = FallingProd(n, k);
        var prodFail = FallingProd(n - cPrime, k);
        return (long)RoundDivToEven(BpsScale * (prodTotal - prodFail), prodTotal);
    }

    /// <summary>
    /// Exact Cliff's delta effect size <c>(#(x &gt; y) - #(x &lt; y)) / (|xs| * |ys|)</c> in <c>[-10000, 10000]</c> bps.
    /// </summary>
    public static long CliffsDeltaBps(IReadOnlyList<long>? xsBps, IReadOnlyList<long>? ysBps)
    {
        if (xsBps is null || ysBps is null || xsBps.Count == 0 || ysBps.Count == 0)
        {
            return 0L;
        }

        var gt = BigInteger.Zero;
        var lt = BigInteger.Zero;
        for (var i = 0; i < xsBps.Count; i++)
        {
            var x = xsBps[i];
            for (var j = 0; j < ysBps.Count; j++)
            {
                var y = ysBps[j];
                if (y < x)
                {
                    gt++;
                }
                else if (x < y)
                {
                    lt++;
                }
            }
        }

        var denom = (BigInteger)xsBps.Count * ysBps.Count;
        return (long)RoundDivToEven(BpsScale * (gt - lt), denom);
    }

    /// <summary>Qualitative magnitude band for Cliff's delta in basis points.</summary>
    public static string InterpretCliffsDelta(long deltaBps)
    {
        var abs = deltaBps < 0
            ? (deltaBps == long.MinValue ? long.MaxValue : -deltaBps)
            : deltaBps;
        if (abs < 1470)
        {
            return "negligible";
        }

        if (abs < 3300)
        {
            return "small";
        }

        if (abs < 4740)
        {
            return "medium";
        }

        return "large";
    }

    /// <summary>
    /// Exact two-sided binomial / McNemar paired sign test p-value over discordant counts
    /// <c>(winsA, winsB)</c> in <c>[0, 10000]</c> bps.
    /// </summary>
    public static long ExactPairedSignPValueBps(int winsA, int winsB)
    {
        var a = Math.Max(0, winsA);
        var b = Math.Max(0, winsB);
        var n = a + b;
        if (n == 0)
        {
            return BpsScale;
        }

        var k = Math.Min(a, b);
        var tailSum = BigInteger.Zero;
        for (var i = 0; i <= k; i++)
        {
            tailSum += Binom(n, i);
        }

        return (long)Clamp01Bps(RoundDivToEven(BpsScale * 2 * tailSum, Pow2(n)));
    }

    /// <summary>
    /// Step-down Holm-Bonferroni p-value adjustment in <c>[0, 10000]</c> bps, returned in input order.
    /// </summary>
    public static IReadOnlyList<long> HolmBonferroniBps(IReadOnlyList<long>? pValuesBps)
    {
        if (pValuesBps is null || pValuesBps.Count == 0)
        {
            return Array.Empty<long>();
        }

        var m = pValuesBps.Count;
        var indexed = new (int OrigIdx, long P)[m];
        for (var i = 0; i < m; i++)
        {
            indexed[i] = (i, Clamp01Bps(pValuesBps[i]));
        }

        Array.Sort(indexed, static (a, b) =>
        {
            var cmp = a.P.CompareTo(b.P);
            return cmp != 0 ? cmp : a.OrigIdx.CompareTo(b.OrigIdx);
        });

        var result = new long[m];
        var prevMax = 0L;
        for (var rank = 0; rank < m; rank++)
        {
            long rem = m - rank;
            var scaled = Clamp01Bps(indexed[rank].P * rem);
            var adj = Math.Max(prevMax, scaled);
            prevMax = adj;
            result[indexed[rank].OrigIdx] = adj;
        }

        return result;
    }

    /// <summary>
    /// Deterministic paired bootstrap 95% confidence interval for the mean paired difference
    /// using a SplitMix64 PRNG and exact integer <see cref="RoundDivToEven(BigInteger, BigInteger)"/>.
    /// </summary>
    public static (long LowerBps, long UpperBps) PairedBootstrapMeanDiff95Bps(
        IReadOnlyList<long>? pairedDiffsBps,
        int iterations = 2000,
        ulong seed = 20261213UL)
    {
        if (pairedDiffsBps is null || pairedDiffsBps.Count == 0)
        {
            return (0L, 0L);
        }

        var n = pairedDiffsBps.Count;
        if (n == 1)
        {
            return (pairedDiffsBps[0], pairedDiffsBps[0]);
        }

        if (iterations <= 0)
        {
            var sum = BigInteger.Zero;
            for (var i = 0; i < n; i++)
            {
                sum += pairedDiffsBps[i];
            }

            var mean = (long)RoundDivToEven(sum, n);
            return (mean, mean);
        }

        var bootMeans = new long[iterations];
        var state = seed;
        for (var b = 0; b < iterations; b++)
        {
            var bootSum = BigInteger.Zero;
            for (var i = 0; i < n; i++)
            {
                var idx = NextBoundedIndex(ref state, n);
                bootSum += pairedDiffsBps[idx];
            }

            bootMeans[b] = (long)RoundDivToEven(bootSum, n);
        }

        Array.Sort(bootMeans);
        var loIdx = (int)RoundDivToEven(25L * (iterations - 1), 1000L);
        loIdx = Math.Clamp(loIdx, 0, iterations - 1);
        var hiIdx = (iterations - 1) - loIdx;
        return (bootMeans[loIdx], bootMeans[hiIdx]);
    }

    private static BigInteger FallingProd(int m, int k)
    {
        var acc = BigInteger.One;
        for (var i = 0; i < k; i++)
        {
            acc *= Math.Max(0, m - i);
        }

        return acc;
    }

    private static int NextBoundedIndex(ref ulong state, int bound)
    {
        var z = SplitMix64Next(ref state);
        return (int)(((z >> 32) * (ulong)bound) >> 32);
    }

    private static ulong SplitMix64Next(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}

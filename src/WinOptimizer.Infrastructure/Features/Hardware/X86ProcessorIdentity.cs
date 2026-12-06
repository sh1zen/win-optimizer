using System.Runtime.Intrinsics.X86;
using WinOptimizer.Core.Features.Benchmark;

namespace WinOptimizer.Infrastructure.Features.Hardware;

/// <summary>Reads x86 processor identity and the instruction sets exposed to the current process.</summary>
internal static class X86ProcessorIdentity
{
    internal static BenchmarkProcessor? Read()
    {
        if (!X86Base.IsSupported || X86Base.CpuId(0, 0).Eax < 1) return null;
        var (signature, _, _, features) = X86Base.CpuId(1, 0);
        var (family, model, stepping) = DecodeSignature(signature);

        var instructions = new List<string>();
        if ((features & (1 << 23)) != 0) instructions.Add("MMX");
        if (Sse.IsSupported) instructions.Add("SSE");
        if (Sse2.IsSupported) instructions.Add("SSE2");
        if (Sse3.IsSupported) instructions.Add("SSE3");
        if (Ssse3.IsSupported) instructions.Add("SSSE3");
        if (Sse41.IsSupported) instructions.Add("SSE4.1");
        if (Sse42.IsSupported) instructions.Add("SSE4.2");
        if (Avx.IsSupported) instructions.Add("AVX");
        if (Avx2.IsSupported) instructions.Add("AVX2");
        if (Fma.IsSupported) instructions.Add("FMA");
        if (Avx512F.IsSupported) instructions.Add("AVX-512F");
        return new(family, model, stepping, instructions);
    }

    internal static (int Family, int Model, int Stepping) DecodeSignature(int signature)
    {
        var family = (signature >> 8) & 0xF;
        var model = (signature >> 4) & 0xF;
        if (family is 6 or 15) model |= ((signature >> 16) & 0xF) << 4;
        if (family == 15) family += (signature >> 20) & 0xFF;
        return (family, model, signature & 0xF);
    }
}

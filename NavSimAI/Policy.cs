using System.IO.Compression;
using System.Text;

namespace NavSimAI;

// Reads the six C-order float32 arrays emitted by network.py Net.save.
// No Python, engine objects, temporary files or mutable shared inference buffers.
internal sealed class Policy
{
    private readonly float[][] weights;

    public Policy()
    {
        using var stream = typeof(Policy).Assembly.GetManifestResourceStream("NavSimAI.policy.npz")
            ?? throw new InvalidDataException("No embedded NavSim checkpoint.");
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        weights = [
            Read(zip, 0, 64, 48), Read(zip, 1, 48),
            Read(zip, 2, 48, 48), Read(zip, 3, 48),
            Read(zip, 4, 48, 25), Read(zip, 5, 25)
        ];
    }

    private static float[] Read(ZipArchive archive, int index, int rows, int columns = 0)
    {
        string name = $"arr_{index}.npy";
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException(name);
        using var input = new BinaryReader(entry.Open());
        if (input.ReadByte() != 0x93 || Encoding.ASCII.GetString(input.ReadBytes(5)) != "NUMPY")
            throw new InvalidDataException(name);
        byte version = input.ReadByte();
        input.ReadByte();
        int length = version switch
        {
            1 => input.ReadUInt16(),
            2 or 3 => input.ReadInt32(),
            _ => throw new InvalidDataException(name)
        };
        if (length is < 1 or > 8192) throw new InvalidDataException(name);
        string header = Encoding.ASCII.GetString(input.ReadBytes(length)).Replace(" ", "");
        string shape = columns == 0 ? $"({rows},)" : $"({rows},{columns})";
        int count = rows * Math.Max(1, columns);
        if (!header.Contains("'descr':'<f4'") || !header.Contains("'fortran_order':False") ||
            !header.Contains("'shape':" + shape) || entry.Length != (version == 1 ? 10 : 12) + length + 4 * count)
            throw new InvalidDataException($"Expected float32 {shape} in {name}.");
        var result = new float[count];
        for (int i = 0; i < count; ++i)
        {
            result[i] = input.ReadSingle();
            if (!float.IsFinite(result[i])) throw new InvalidDataException(name);
        }
        return result;
    }

    private void Dense(ReadOnlySpan<float> x, Span<float> y, int layer)
    {
        var w = weights[layer * 2];
        var bias = weights[layer * 2 + 1];
        for (int j = 0; j < y.Length; ++j)
        {
            float sum = bias[j];
            for (int i = 0; i < x.Length; ++i) sum += x[i] * w[i * y.Length + j];
            y[j] = layer == 2 ? sum : MathF.Tanh(sum);
        }
    }

    public int Choose(ReadOnlySpan<float> x)
    {
        if (x.Length != 64) throw new ArgumentException("Expected a NavSim observation.");
        Span<float> h = stackalloc float[48], f = stackalloc float[48], z = stackalloc float[25];
        Dense(x[..55], h, 0); // Omit rows for the nine masked inputs (always zero).
        Dense(h, f, 1);
        Dense(f, z, 2);
        int best = 0;
        for (int i = 0; i < 24; ++i)
        {
            if (!float.IsFinite(z[i])) throw new InvalidDataException("Non-finite policy score.");
            if (z[i] > z[best]) best = i;
        }
        return best; // z[24] estimates value and is never an action.
    }
}

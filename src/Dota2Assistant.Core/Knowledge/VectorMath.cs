namespace Dota2Assistant.Core.Knowledge;

/// <summary>
/// The math behind the vector search, written by hand so it's easy to follow.
///
/// An embedding is a list of numbers (768 for EmbeddingGemma) that places a text in a "meaning space": texts about
/// the same thing get vectors that point in a similar direction. Cosine similarity measures that direction:
/// 1 = same direction, 0 = unrelated. If every vector is first scaled to length 1 (normalized), the cosine is just the
/// dot product, so a search is one multiply-and-add loop per note.
/// </summary>
public static class VectorMath
{
    /// <summary>Scales a vector to length 1 (in a copy). A zero vector stays zero.</summary>
    public static float[] Normalize(float[] v)
    {
        double sum = 0;
        foreach (var x in v) sum += x * x;
        var length = Math.Sqrt(sum);
        if (length == 0) return (float[])v.Clone();
        return v.Select(x => (float)(x / length)).ToArray();
    }

    /// <summary>Sum of a[i] * b[i]. For normalized vectors this is the cosine similarity.</summary>
    public static double Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length) throw new ArgumentException($"Vectors have different sizes ({a.Length} and {b.Length}).");
        double sum = 0;
        for (var i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    /// <summary>Cosine similarity of any two vectors, normalized or not.</summary>
    public static double Cosine(float[] a, float[] b) => Dot(Normalize(a), Normalize(b));

    /// <summary>Packs a vector into bytes for a SQLite BLOB column (4 bytes per number).</summary>
    public static byte[] ToBytes(float[] v)
    {
        var bytes = new byte[v.Length * sizeof(float)];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static float[] FromBytes(byte[] bytes)
    {
        var v = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, v, 0, v.Length * sizeof(float));
        return v;
    }
}

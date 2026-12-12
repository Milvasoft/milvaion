namespace Milvaion.Ai;

/// <summary>
/// Texts to turn into vectors.
/// </summary>
public record AiEmbeddingRequest
{
    /// <summary>The connection. Set by <see cref="IAiClient"/>.</summary>
    public AiProviderConfig Config { get; init; }

    /// <summary>Overrides the connection's key when set.</summary>
    public string ApiKey { get; init; }

    /// <summary>The embedding model.</summary>
    public string Model { get; init; }

    /// <summary>The texts, in order.</summary>
    public IReadOnlyList<string> Inputs { get; init; } = [];

    /// <summary>Length of the vectors, for models that can shorten them; null for the model's own.</summary>
    public int? Dimensions { get; init; }
}

/// <summary>
/// The vectors of an <see cref="AiEmbeddingRequest"/>, in the order of its inputs.
/// </summary>
public record AiEmbeddingResult
{
    /// <summary>One vector a text.</summary>
    public IReadOnlyList<float[]> Vectors { get; init; } = [];

    /// <summary>The model that answered.</summary>
    public string Model { get; init; }

    /// <summary>Tokens the provider counted, when it said.</summary>
    public long? InputTokens { get; init; }
}

/// <summary>
/// Vector arithmetic for embeddings.
/// </summary>
public static class AiVectors
{
    /// <summary>
    /// The vector scaled to length 1, so that the cosine similarity of two is their dot product. A zero vector stays as it is.
    /// </summary>
    public static float[] Normalize(float[] vector)
    {
        var length = MathF.Sqrt(Dot(vector, vector));

        if (length == 0 || float.IsNaN(length))
            return vector;

        var result = new float[vector.Length];

        for (var i = 0; i < vector.Length; i++)
            result[i] = vector[i] / length;

        return result;
    }

    /// <summary>
    /// Cosine similarity of two vectors of length 1: their dot product. Vectors of different lengths are not similar.
    /// </summary>
    public static float Similarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b) => a.Length == b.Length ? Dot(a, b) : 0;

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sum = System.Numerics.Vector<float>.Zero;
        var width = System.Numerics.Vector<float>.Count;
        var i = 0;

        for (; i <= a.Length - width; i += width)
            sum += new System.Numerics.Vector<float>(a[i..]) * new System.Numerics.Vector<float>(b[i..]);

        var total = System.Numerics.Vector.Sum(sum);

        for (; i < a.Length; i++)
            total += a[i] * b[i];

        return total;
    }
}

using System.Runtime.CompilerServices;

namespace Milvaion.Ai;

internal static class AiStreamErrors
{
    /// <summary>
    /// Enumerates <paramref name="source"/>, turning its exceptions into what <paramref name="map"/> returns. Null keeps the original.
    /// </summary>
    public static async IAsyncEnumerable<T> MapErrors<T>(this IAsyncEnumerable<T> source, Func<Exception, AiProviderException> map, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var enumerator = source.GetAsyncEnumerator(cancellationToken);

        while (true)
        {
            bool moved;

            try
            {
                moved = await enumerator.MoveNextAsync();
            }
            catch (Exception ex)
            {
                if (map(ex) is { } mapped)
                    throw mapped;

                throw;
            }

            if (!moved)
                yield break;

            yield return enumerator.Current;
        }
    }
}

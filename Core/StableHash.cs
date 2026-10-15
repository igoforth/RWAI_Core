namespace AICore;

// Process-independent 32-bit key for persisted lookups. string.GetHashCode is randomized per process on .NET Core.
public static class StableHash
{
    public static int Fnv1a32(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        const uint offset = 2166136261;
        const uint prime = 16777619;
        uint hash = offset;
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= prime;
        }
        return unchecked((int)hash);
    }
}

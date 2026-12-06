// =====================================================================================
// Base62 = [0-9a-zA-Z]: URL-safe without escaping, case-sensitive, denser than hex/Base36.
//   7 chars -> 62^7 = 3,521,614,606,208 codes (~3.5 trillion)
//  11 chars -> enough for any 64-bit id (Snowflake)
// =====================================================================================

namespace SystemDesign.UrlShortener.ShortCodeEncoding;

public static class Base62Encoder
{
    private const string Alphabet = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const int Base = 62;

    public static string Encode(ulong value, int minLength = 1)
    {
        Span<char> buffer = stackalloc char[11]; // max length for ulong
        var position = buffer.Length;
        do
        {
            buffer[--position] = Alphabet[(int)(value % Base)];
            value /= Base;
        }
        while (value > 0);

        var encoded = new string(buffer[position..]);
        return encoded.Length >= minLength ? encoded : encoded.PadLeft(minLength, Alphabet[0]);
    }

    public static ulong Decode(ReadOnlySpan<char> code)
    {
        ulong value = 0;
        foreach (var c in code)
        {
            var digit = Alphabet.IndexOf(c);
            if (digit < 0)
            {
                throw new FormatException($"'{c}' is not a Base62 character.");
            }

            value = checked((value * Base) + (ulong)digit);
        }

        return value;
    }
}

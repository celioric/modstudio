using System.Globalization;

namespace ModStudio.Core.Protocol;

/// <summary>Conversão bytes ↔ texto hexadecimal no formato que os técnicos usam ("01 03 00 00").</summary>
public static class Hex
{
    public static string Format(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return string.Empty;
        return string.Create(bytes.Length * 3 - 1, bytes.ToArray(), static (dst, src) =>
        {
            const string digits = "0123456789ABCDEF";
            for (int i = 0, j = 0; i < src.Length; i++)
            {
                if (i > 0) dst[j++] = ' ';
                dst[j++] = digits[src[i] >> 4];
                dst[j++] = digits[src[i] & 0xF];
            }
        });
    }

    /// <summary>Aceita espaços, hífens, dois-pontos e o prefixo 0x entre os bytes.</summary>
    public static byte[] Parse(string text)
    {
        var clean = new System.Text.StringBuilder(text.Length);
        foreach (var token in text.Split([' ', '-', ':', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            clean.Append(token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? token[2..] : token);
        string s = clean.ToString();
        if (s.Length % 2 != 0) throw new FormatException("Quantidade ímpar de dígitos hexadecimais.");
        var r = new byte[s.Length / 2];
        for (int i = 0; i < r.Length; i++)
            r[i] = byte.Parse(s.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return r;
    }
}

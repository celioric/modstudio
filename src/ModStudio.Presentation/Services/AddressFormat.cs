using System.Globalization;
using ModStudio.Core.Analysis;

namespace ModStudio.Presentation.Services;

/// <summary>Endereços na notação escolhida em Configurações.</summary>
public static class AddressFormat
{
    public static int ModiconBase(DataTable t) => t switch
    {
        DataTable.Coil            => 1,
        DataTable.DiscreteInput   => 10001,
        DataTable.InputRegister   => 30001,
        _                         => 40001,
    };

    public static string Format(DataTable table, int address, AddressNotation n)
    {
        if (n == AddressNotation.Protocol) return address.ToString(CultureInfo.InvariantCulture);
        // Acima de 9999 o Modicon passa para 6 dígitos (400001…).
        int b = ModiconBase(table);
        if (address >= 9999) b = b == 1 ? 1 : (b - 1) * 10 + 1;
        return (b + address).ToString(table == DataTable.Coil ? "00000" : "0", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Lê um endereço digitado. Em Modicon aceita a forma completa (40001) ou só o
    /// número 1-based (1 = primeiro); em protocolo, 0-based direto.
    /// </summary>
    public static bool TryParse(string text, DataTable table, AddressNotation n, out ushort address)
    {
        address = 0;
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) || v < 0) return false;
        int a;
        if (n == AddressNotation.Protocol) a = v;
        else
        {
            int b5 = ModiconBase(table), b6 = b5 == 1 ? 1 : (b5 - 1) * 10 + 1;
            if (table != DataTable.Coil && v >= b6 && v < b6 + 65536 && v >= 100000) a = v - b6;
            else if (table != DataTable.Coil && v >= b5 && v < b5 + 9999) a = v - b5;
            else if (v >= 1) a = v - 1;
            else return false;
        }
        if (a is < 0 or > 65535) return false;
        address = (ushort)a;
        return true;
    }

    /// <summary>
    /// Troca de tabela num campo de endereço: em Modicon reescreve o prefixo mantendo o
    /// deslocamento (40011 → 30011 ao passar de holding para input). Em protocolo, ou se o
    /// texto não for um endereço válido na tabela antiga, devolve o texto como está.
    /// </summary>
    public static string Retarget(string text, DataTable from, DataTable to, AddressNotation n)
    {
        if (n == AddressNotation.Protocol || from == to) return text;
        return TryParse(text, from, n, out var a) ? Format(to, a, n) : text;
    }

    public static string TableName(DataTable t) => t switch
    {
        DataTable.Coil            => "Coils (0x)",
        DataTable.DiscreteInput   => "Discrete inputs (1x)",
        DataTable.InputRegister   => "Input registers (3x)",
        _                         => "Holding registers (4x)",
    };
}

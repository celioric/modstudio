using System.Globalization;
using ModStudio.Core.Analysis;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Identifica uma série de gráfico: canal (nome do device ou da captura), escravo, tabela e endereço.</summary>
public readonly record struct SeriesKey(string Channel, byte Unit, DataTable Table, ushort Address)
{
    public string Id => string.Create(CultureInfo.InvariantCulture, $"{Channel}|{Unit}|{(int)Table}|{Address}");

    public static bool TryParse(string id, out SeriesKey key)
    {
        key = default;
        var p = id.Split('|');
        if (p.Length != 4 || !byte.TryParse(p[1], out var u) || !int.TryParse(p[2], out var t) || !ushort.TryParse(p[3], out var a)) return false;
        key = new SeriesKey(p[0], u, (DataTable)t, a);
        return true;
    }
}

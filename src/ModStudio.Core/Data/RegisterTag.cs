using System.Globalization;
using System.Text.Json.Serialization;
using ModStudio.Core.Analysis;

namespace ModStudio.Core.Data;

/// <summary>
/// Nome e formato de um endereço, definidos pelo técnico: como o valor aparece na
/// tabela de dados, no simulador de escravo e no gráfico. Fica salvo no projeto.
/// </summary>
public sealed class RegisterTag
{
    public DataTable        Table   { get; set; } = DataTable.HoldingRegister;
    public ushort           Address { get; set; }
    public string           Name    { get; set; } = "";
    public RegisterDataType Type    { get; set; } = RegisterDataType.Int16;
    public WordOrder        Order   { get; set; } = WordOrder.ABCD;
    /// <summary>Valor exibido = bruto × Scale + Offset.</summary>
    public double           Scale   { get; set; } = 1;
    public double           Offset  { get; set; }
    public string           Unit    { get; set; } = "";
    /// <summary>Casas decimais; nulo = automático.</summary>
    public int?             Decimals { get; set; }
    /// <summary>
    /// Faixa de engenharia (já com escala), ex.: 0–150 kW. Fixa o eixo do gráfico; nulo = automático
    /// pelos dados. Pode ter só um dos lados.
    /// </summary>
    public double?          Min     { get; set; }
    public double?          Max     { get; set; }

    public int RegisterCount => Table is DataTable.Coil or DataTable.DiscreteInput ? 1 : RegisterCodec.RegisterCount(Type);

    /// <summary>Tipos que não fazem conta (hex e binário) ignoram escala e casas.</summary>
    public bool IsNumeric => Type is not (RegisterDataType.Hex16 or RegisterDataType.Binary16);

    public bool HasScaling => Scale != 1 || Offset != 0;

    [JsonIgnore] public bool HasRange => Min is not null || Max is not null;

    /// <summary>Nada além do padrão (sem nome, Int16, sem escala, unidade, casas nem faixa): não precisa ser guardada.</summary>
    [JsonIgnore]
    public bool IsDefault => Name.Length == 0 && Type == RegisterDataType.Int16 && !HasScaling && Unit.Length == 0 && Decimals is null && !HasRange;
}

/// <summary>Formata valores segundo um <see cref="RegisterTag"/>, em pt-BR.</summary>
public static class TagFormatter
{
    private static readonly CultureInfo PtBr = ModStudio.Core.Data.NumberCulture.Value;   // ponto decimal

    /// <summary>Valor de engenharia (com escala) a partir dos registradores brutos.</summary>
    public static double Value(RegisterTag tag, ReadOnlySpan<ushort> regs) =>
        RegisterCodec.Decode(regs, tag.Type, tag.Order) * tag.Scale + tag.Offset;

    public static string Format(RegisterTag tag, ReadOnlySpan<ushort> regs)
    {
        if (regs.Length < tag.RegisterCount) return "—";
        if (!tag.IsNumeric || (!tag.HasScaling && tag.Decimals is null && tag.Type is not (RegisterDataType.Float32 or RegisterDataType.Float64)))
        {
            return tag.IsNumeric
                ? RegisterCodec.Decode(regs, tag.Type, tag.Order).ToString("N0", PtBr)
                : RegisterCodec.Format(regs, tag.Type, tag.Order);
        }
        double v = Value(tag, regs);
        if (double.IsNaN(v) || double.IsInfinity(v)) return v.ToString(PtBr);
        string fmt = tag.Decimals is int d ? "N" + Math.Clamp(d, 0, 9) : AutoFormat(v);
        return v.ToString(fmt, PtBr);
    }

    /// <summary>Converte o texto digitado em registradores (desfaz a escala).</summary>
    public static bool TryParse(RegisterTag tag, string text, out ushort[] regs)
    {
        regs = [];
        text = text.Trim();
        try
        {
            switch (tag.Type)
            {
                case RegisterDataType.Hex16:
                    string h = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
                    if (!ushort.TryParse(h.Replace(" ", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hv)) return false;
                    regs = [hv];
                    return true;
                case RegisterDataType.Binary16:
                    regs = [Convert.ToUInt16(text.Replace(" ", "").Replace("_", ""), 2)];
                    return true;
            }
            if (!NumberCulture.TryParse(text, out var eng)) return false;
            double raw = tag.Scale == 0 ? eng : (eng - tag.Offset) / tag.Scale;
            if (tag.Type is not (RegisterDataType.Float32 or RegisterDataType.Float64)) raw = Math.Round(raw);
            regs = RegisterCodec.Encode(raw, tag.Type, tag.Order);
            return true;
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) { return false; }
    }

    private static string AutoFormat(double v)
    {
        // Sem zeros à direita: 68,4 e não 68,40. Valores pequenos ganham mais casas.
        // Muito grandes ou muito pequenos (comum ao ler um float na ordem errada) vão em notação
        // científica, para caber na coluna: 3,403E+38 em vez de 39 dígitos.
        double a = Math.Abs(v);
        if (a >= 1e9 || a is > 0 and < 1e-5) return "0.###E+0";
        return a is > 0 and < 1 ? "#,##0.#####" : "#,##0.###";
    }
}

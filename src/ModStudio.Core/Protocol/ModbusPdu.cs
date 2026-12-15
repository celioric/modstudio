namespace ModStudio.Core.Protocol;

/// <summary>
/// PDU Modbus (código de função + dados), sem endereço de escravo, CRC ou cabeçalho MBAP.
/// É a parte comum a RTU e TCP. Imutável: o array interno nunca é exposto para escrita.
/// </summary>
public sealed class ModbusPdu : IEquatable<ModbusPdu>
{
    /// <summary>Tamanho máximo do PDU (256 bytes no RTU − endereço − CRC).</summary>
    public const int MaxLength = 253;

    private readonly byte[] _bytes;

    public ModbusPdu(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 1) throw new ArgumentException("PDU vazio.", nameof(bytes));
        _bytes = bytes.ToArray();
    }

    public ReadOnlySpan<byte> Span   => _bytes;
    public ReadOnlyMemory<byte> Memory => _bytes;
    public int  Length       => _bytes.Length;
    public byte RawFunction  => _bytes[0];
    public FunctionCode Function => (FunctionCode)(_bytes[0] & 0x7F);
    public bool IsException  => (_bytes[0] & FunctionCodeInfo.ExceptionFlag) != 0;

    /// <summary>Código de exceção, se for uma resposta de exceção com o byte presente.</summary>
    public ExceptionCode? Exception => IsException && _bytes.Length >= 2 ? (ExceptionCode)_bytes[1] : null;

    public byte[] ToArray() => (byte[])_bytes.Clone();

    public override string ToString() => Hex.Format(_bytes);

    public bool Equals(ModbusPdu? other) => other is not null && _bytes.AsSpan().SequenceEqual(other._bytes);
    public override bool Equals(object? obj) => Equals(obj as ModbusPdu);
    public override int GetHashCode()
    {
        var h = new HashCode();
        h.AddBytes(_bytes);
        return h.ToHashCode();
    }
}

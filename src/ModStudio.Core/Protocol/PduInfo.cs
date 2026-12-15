namespace ModStudio.Core.Protocol;

/// <summary>
/// Resultado da decodificação de um PDU: campos que o analisador mostra e os
/// problemas encontrados. Campos que não se aplicam à função ficam nulos.
/// </summary>
public sealed class PduInfo
{
    public required PduDirection Direction { get; init; }
    public required ModbusPdu    Pdu       { get; init; }

    public byte          RawFunction => Pdu.RawFunction;
    public FunctionCode  Function    => Pdu.Function;
    public bool          IsException => Pdu.IsException;
    public ExceptionCode? Exception  => Pdu.Exception;

    /// <summary>Endereço inicial (leitura/escrita) ou endereço do registrador/bobina.</summary>
    public ushort? Address  { get; init; }
    /// <summary>Quantidade de bits/registradores pedida ou confirmada.</summary>
    public ushort? Quantity { get; init; }
    /// <summary>Byte count declarado no telegrama, quando existe.</summary>
    public int?    ByteCount { get; init; }

    /// <summary>Endereço/quantidade de escrita da função 17 (Read/Write Multiple).</summary>
    public ushort? WriteAddress  { get; init; }
    public ushort? WriteQuantity { get; init; }

    /// <summary>Valores de registradores (lidos ou escritos).</summary>
    public ushort[]? Registers { get; init; }
    /// <summary>Valores de bits (lidos ou escritos). Numa resposta de leitura sem o pedido,
    /// vêm todos os bits do byte count (múltiplo de 8).</summary>
    public bool[]?   Bits      { get; init; }

    /// <summary>Sub-função (Diagnostics 08) ou MEI type (2B).</summary>
    public ushort? SubFunction { get; init; }
    /// <summary>Bytes de dados não interpretados (ex.: Report Server ID, 08).</summary>
    public byte[]? Payload { get; init; }

    /// <summary>Problemas de formato (tamanho, limites, byte count). Vazio = telegrama válido.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];
    public bool IsValid => Errors.Count == 0;

    /// <summary>Resumo de uma linha para a lista de telegramas.</summary>
    public string Summary { get; init; } = string.Empty;

    public override string ToString() => Summary;
}

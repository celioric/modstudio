using ModStudio.Core.Analysis;

namespace ModStudio.Core.Slave;

/// <summary>Alteração no mapa: quem mudou o quê.</summary>
public readonly record struct MapChange(DataTable Table, ushort Address, int Count, MapChangeSource Source);

public enum MapChangeSource
{
    /// <summary>Escrita recebida de um mestre na rede.</summary>
    Remote,
    /// <summary>Edição pelo técnico na tela ou por script.</summary>
    Local,
}

/// <summary>
/// As quatro tabelas Modbus de um escravo simulado, como no Modsim: 65536 posições
/// cada, editáveis pela tela e pela rede. Thread-safe (a rede escreve de outras threads).
/// </summary>
public sealed class RegisterMap
{
    private readonly bool[]   _coils    = new bool[65536];
    private readonly bool[]   _discrete = new bool[65536];
    private readonly ushort[] _input    = new ushort[65536];
    private readonly ushort[] _holding  = new ushort[65536];
    private readonly object   _lock     = new();

    /// <summary>
    /// Faixas válidas por tabela. Vazio = todos os endereços existem. Fora delas o
    /// escravo responde exceção 02, como um equipamento real com mapa limitado.
    /// </summary>
    public Dictionary<DataTable, List<(ushort Start, int Count)>> ValidRanges { get; } = [];

    public event Action<MapChange>? Changed;

    public bool IsValid(DataTable table, ushort address, int count)
    {
        if (address + count > 0x10000) return false;
        lock (ValidRanges)
        {
            if (!ValidRanges.TryGetValue(table, out var ranges) || ranges.Count == 0) return true;
            return ranges.Any(r => address >= r.Start && address + count <= r.Start + r.Count);
        }
    }

    public bool[] ReadBits(DataTable table, ushort address, int count)
    {
        var src = table == DataTable.Coil ? _coils : table == DataTable.DiscreteInput ? _discrete : throw new ArgumentException("Tabela de bits esperada.", nameof(table));
        lock (_lock) return src.AsSpan(address, count).ToArray();
    }

    public ushort[] ReadRegisters(DataTable table, ushort address, int count)
    {
        var src = table == DataTable.HoldingRegister ? _holding : table == DataTable.InputRegister ? _input : throw new ArgumentException("Tabela de registradores esperada.", nameof(table));
        lock (_lock) return src.AsSpan(address, count).ToArray();
    }

    public void WriteBits(DataTable table, ushort address, ReadOnlySpan<bool> values, MapChangeSource source = MapChangeSource.Local)
    {
        var dst = table == DataTable.Coil ? _coils : table == DataTable.DiscreteInput ? _discrete : throw new ArgumentException("Tabela de bits esperada.", nameof(table));
        lock (_lock) values.CopyTo(dst.AsSpan(address));
        Changed?.Invoke(new MapChange(table, address, values.Length, source));
    }

    public void WriteRegisters(DataTable table, ushort address, ReadOnlySpan<ushort> values, MapChangeSource source = MapChangeSource.Local)
    {
        var dst = table == DataTable.HoldingRegister ? _holding : table == DataTable.InputRegister ? _input : throw new ArgumentException("Tabela de registradores esperada.", nameof(table));
        lock (_lock) values.CopyTo(dst.AsSpan(address));
        Changed?.Invoke(new MapChange(table, address, values.Length, source));
    }

    /// <summary>Mask Write (16): (atual AND and) OR (or AND NOT and), atômico.</summary>
    public ushort MaskWrite(ushort address, ushort andMask, ushort orMask, MapChangeSource source = MapChangeSource.Remote)
    {
        ushort result;
        lock (_lock)
        {
            result = (ushort)((_holding[address] & andMask) | (orMask & ~andMask));
            _holding[address] = result;
        }
        Changed?.Invoke(new MapChange(DataTable.HoldingRegister, address, 1, source));
        return result;
    }

    public ushort this[DataTable table, ushort address]
    {
        get => table switch
        {
            DataTable.Coil => ReadBits(table, address, 1)[0] ? (ushort)1 : (ushort)0,
            DataTable.DiscreteInput => ReadBits(table, address, 1)[0] ? (ushort)1 : (ushort)0,
            _ => ReadRegisters(table, address, 1)[0],
        };
        set
        {
            if (table is DataTable.Coil or DataTable.DiscreteInput) WriteBits(table, address, [value != 0]);
            else WriteRegisters(table, address, [value]);
        }
    }

    /// <summary>Zera tudo.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_coils); Array.Clear(_discrete); Array.Clear(_input); Array.Clear(_holding);
        }
        foreach (var t in Enum.GetValues<DataTable>()) Changed?.Invoke(new MapChange(t, 0, 65536, MapChangeSource.Local));
    }
}

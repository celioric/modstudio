using System.Collections.ObjectModel;
using System.Globalization;
using ModStudio.Core.Analysis;
using ModStudio.Core.Data;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Um bit no painel de bits (índice 0 = menos significativo).</summary>
public sealed partial class BitCell : ObservableObject
{
    public required int Index { get; init; }
    public string IndexText => Index.ToString(CultureInfo.InvariantCulture);
    /// <summary>Espaço depois de cada nibble (bits 12, 8, 4…), para ler em grupos de 4.</summary>
    public bool NibbleGap => Index % 4 == 0 && Index % 16 != 0;
    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private bool _isKnown;
    public string Text => IsKnown ? (IsOn ? "1" : "0") : "·";
    partial void OnIsOnChanged(bool value) => OnPropertyChanged(nameof(Text));
    partial void OnIsKnownChanged(bool value) => OnPropertyChanged(nameof(Text));
}

/// <summary>
/// Painel "Bits" da Tabela de dados: os bits do registrador selecionado (word, 16 bits) ou dele
/// com o seguinte (dword, 32 bits), atualizados a cada leitura.
/// </summary>
public sealed partial class BitsViewModel : ObservableObject
{
    public BitsViewModel()
    {
        // Linhas de 16 bits, mais significativo à esquerda.
        for (int i = 31; i >= 16; i--) High.Add(new BitCell { Index = i });
        for (int i = 15; i >= 0; i--) Low.Add(new BitCell { Index = i });
    }

    /// <summary>Bits 31–16 (só em dword).</summary>
    public ObservableCollection<BitCell> High { get; } = [];
    /// <summary>Bits 15–0.</summary>
    public ObservableCollection<BitCell> Low { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsWord))] private bool _isDword;
    /// <summary>Dword com as words trocadas (CDAB): a word baixa vem no primeiro registrador.</summary>
    [ObservableProperty] private bool _swapWords;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _hexText = "—";
    [ObservableProperty] private string _unsignedText = "—";
    [ObservableProperty] private string _signedText = "—";
    [ObservableProperty] private string? _note;

    public bool IsWord { get => !IsDword; set => IsDword = !value; }

    private DataTable _table;
    private ushort _address;
    private AddressNotation _notation;
    private ushort? _first, _second;
    private bool _hasSecond;

    private bool _loading;
    partial void OnIsDwordChanged(bool value) { if (!_loading) Refresh(); }
    partial void OnSwapWordsChanged(bool value) { if (!_loading) Refresh(); }

    /// <summary>Mostra o endereço; <paramref name="hasNext"/> diz se o seguinte também é lido (dword possível).</summary>
    public void Target(DataTable table, ushort address, AddressNotation notation, bool hasNext, RegisterTag? tag)
    {
        _table = table; _address = address; _notation = notation; _hasSecond = hasNext;
        // Abre no tamanho do formato do endereço: 32 bits ou mais → dword, com a ordem das words dele.
        _loading = true;
        // Segue o formato da linha: 32 bits ou mais → dword na ordem dela; senão word.
        bool wide = tag is not null && tag.RegisterCount >= 2 && hasNext;
        IsDword = wide;
        SwapWords = wide && tag!.Order is WordOrder.CDAB or WordOrder.DCBA;
        _loading = false;
        _first = _second = null;
        Refresh();
    }

    /// <summary>Valores atuais (nulo = ainda sem leitura).</summary>
    public void SetValues(ushort? first, ushort? second)
    {
        if (_first == first && _second == second) return;
        _first = first; _second = second;
        Refresh();
    }

    public bool CanDword => _hasSecond;

    private void Refresh()
    {
        OnPropertyChanged(nameof(CanDword));
        bool dword = IsDword && _hasSecond;
        Title = dword
            ? $"{AddressFormat.Format(_table, _address, _notation)}–{AddressFormat.Format(_table, _address + 1, _notation)}"
            : AddressFormat.Format(_table, _address, _notation);
        Note = IsDword && !_hasSecond ? "O endereço seguinte não faz parte desta leitura: só a word." : null;

        uint? value = null;
        if (!dword) value = _first;
        else if (_first is ushort a && _second is ushort b) value = SwapWords ? (uint)(b << 16 | a) : (uint)(a << 16 | b);

        foreach (var c in Low) { c.IsKnown = value is not null; c.IsOn = value is uint v && (v >> c.Index & 1) == 1; }
        foreach (var c in High) { c.IsKnown = value is not null && dword; c.IsOn = dword && value is uint v && (v >> c.Index & 1) == 1; }

        HexText = value is uint x ? "0x" + x.ToString(dword ? "X8" : "X4", CultureInfo.InvariantCulture) : "—";
        var pt = ModStudio.Core.Data.NumberCulture.Value;
        UnsignedText = value is uint u ? u.ToString("N0", pt) : "—";
        SignedText = value is uint s ? (dword ? ((int)s).ToString("N0", pt) : ((short)s).ToString("N0", pt)) : "—";
    }
}

using ModStudio.Core.Analysis;

namespace ModStudio.Core.Slave;

public enum SimulationKind
{
    /// <summary>Sem simulação: valor só muda pela tela ou pela rede.</summary>
    Fixed,
    /// <summary>Senoide entre Min e Max, no período dado.</summary>
    Sine,
    /// <summary>Rampa de Min a Max no período, e recomeça.</summary>
    Ramp,
    /// <summary>Sorteio entre Min e Max a cada período.</summary>
    Random,
    /// <summary>Alterna Min/Max (ou 0/1 em bits) a cada meio período.</summary>
    Square,
    /// <summary>Soma 1 a cada período (contador), voltando a Min depois de Max.</summary>
    Counter,
}

/// <summary>Variação automática de um endereço do escravo simulado (como o "Simulation" do Modsim).</summary>
public sealed class RegisterSimulation
{
    public DataTable      Table   { get; set; } = DataTable.HoldingRegister;
    public ushort         Address { get; set; }
    public SimulationKind Kind    { get; set; } = SimulationKind.Sine;
    /// <summary>Valores brutos do registrador (0–65535; com sinal, use o equivalente sem sinal).</summary>
    public double Min { get; set; }
    public double Max { get; set; } = 100;
    public double PeriodSeconds { get; set; } = 10;

    public string Describe() => Kind switch
    {
        SimulationKind.Fixed   => Strings.SimD_Fixed,
        SimulationKind.Sine    => UiLanguage.F(Strings.SimD_Sine, Min, Max, PeriodSeconds),
        SimulationKind.Ramp    => UiLanguage.F(Strings.SimD_Ramp, Min, Max, PeriodSeconds),
        SimulationKind.Random  => UiLanguage.F(Strings.SimD_Random, Min, Max, PeriodSeconds),
        SimulationKind.Square  => UiLanguage.F(Strings.SimD_Square, Min, Max, PeriodSeconds),
        SimulationKind.Counter => UiLanguage.F(Strings.SimD_Counter, PeriodSeconds),
        _ => Kind.ToString(),
    };
}

/// <summary>
/// Aplica as simulações ao mapa. <see cref="Compute"/> é puro (testável);
/// <see cref="Step"/> escreve no mapa só quando o valor muda.
/// </summary>
public sealed class RegisterSimulator(RegisterMap map)
{
    private readonly Random _rnd = new();
    private readonly Dictionary<(DataTable, ushort), (long Slot, double Value)> _held = [];

    public RegisterMap Map { get; } = map;

    /// <summary>Valor no instante <paramref name="t"/> (segundos desde o início). Random usa <paramref name="random"/>.</summary>
    public static double Compute(RegisterSimulation s, double t, double previous, Func<double> random)
    {
        double period = s.PeriodSeconds > 0 ? s.PeriodSeconds : 1;
        double phase = t / period - Math.Floor(t / period);
        return s.Kind switch
        {
            SimulationKind.Sine    => s.Min + (s.Max - s.Min) * (0.5 + 0.5 * Math.Sin(2 * Math.PI * phase)),
            SimulationKind.Ramp    => s.Min + (s.Max - s.Min) * phase,
            SimulationKind.Square  => phase < 0.5 ? s.Max : s.Min,
            SimulationKind.Random  => s.Min + (s.Max - s.Min) * random(),
            SimulationKind.Counter => s.Min + Math.Floor(t / period) % (Math.Max(0, s.Max - s.Min) + 1),
            _ => previous,
        };
    }

    public void Step(IEnumerable<RegisterSimulation> sims, double t)
    {
        foreach (var s in sims)
        {
            if (s.Kind == SimulationKind.Fixed) continue;
            var key = (s.Table, s.Address);
            double prev = Map[s.Table, s.Address];
            double v;
            if (s.Kind == SimulationKind.Random)
            {
                // Um sorteio por período, não a cada passo.
                long slot = (long)Math.Floor(t / (s.PeriodSeconds > 0 ? s.PeriodSeconds : 1));
                if (_held.TryGetValue(key, out var h) && h.Slot == slot) continue;
                v = Compute(s, t, prev, _rnd.NextDouble);
                _held[key] = (slot, v);
            }
            else v = Compute(s, t, prev, _rnd.NextDouble);

            if (s.Table is DataTable.Coil or DataTable.DiscreteInput)
            {
                bool b = s.Min == s.Max ? v != 0 : v > (s.Min + s.Max) / 2;
                if (Map[s.Table, s.Address] != (b ? (ushort)1 : (ushort)0)) Map.WriteBits(s.Table, s.Address, [b]);
            }
            else
            {
                ushort raw = (ushort)Math.Clamp(Math.Round(v), 0, 65535);
                if (Map[s.Table, s.Address] != raw) Map.WriteRegisters(s.Table, s.Address, [raw]);
            }
        }
    }
}

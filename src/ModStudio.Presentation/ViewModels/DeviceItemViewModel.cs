using ModStudio.Core.Devices;
using ModStudio.Presentation.Services;

namespace ModStudio.Presentation.ViewModels;

/// <summary>Um device na barra lateral: LED, nome, resumo, estado e o botão liga/desliga.</summary>
public sealed partial class DeviceItemViewModel : ObservableObject, IDisposable
{
    private readonly IUiDispatcher _ui;
    private readonly Action<DeviceItemViewModel, Exception> _onError;

    public DeviceItemViewModel(Device device, IUiDispatcher ui, Action<DeviceItemViewModel, Exception> onError)
    {
        Device = device;
        _ui = ui;
        _onError = onError;
        device.StateChanged += OnStateChanged;
        Refresh();
    }

    public Device Device { get; }
    public DeviceConfig Config => Device.Config;
    public bool IsMaster => Config.Role == DeviceRole.Master;
    public bool IsSlave  => Config.Role == DeviceRole.Slave;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private ConnectionState _state;
    [ObservableProperty] private string _stateText = "";
    [ObservableProperty] private string? _errorText;
    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isBusy;

    public string ToggleTip => IsOn ? $"Desligar {Name}" : $"Colocar {Name} online";

    private void OnStateChanged(Device _) => _ui.Post(Refresh);

    public void Refresh()
    {
        Name = Config.Name;
        Summary = DescribeTwoLines(Config);
        State = Device.State;
        IsOn = Device.IsStarted;
        ErrorText = Device.State == ConnectionState.Fault ? Device.LastError : null;
        StateText = StateTextOf(Device);
        OnPropertyChanged(nameof(ToggleTip));
        OnPropertyChanged(nameof(IsMaster));
        OnPropertyChanged(nameof(IsSlave));
    }

    /// <summary>Estado em texto curto (barra lateral e faixa do device na Tabela de dados).</summary>
    public static string StateTextOf(Device d) => d.State switch
    {
        ConnectionState.Online     => d.OnlineSince is { } since ? $"Online desde {since:HH:mm:ss}" : "Online",
        ConnectionState.Connecting => "Conectando…",
        ConnectionState.Fault      => d.Config.AutoReconnect && d.IsStarted ? $"Falha · tentando de novo a cada {d.Config.ReconnectInterval.TotalSeconds:0} s" : "Falha",
        _                          => "Offline",
    };

    public static string Describe(DeviceConfig c)
    {
        string role = c.Role == DeviceRole.Master ? "Master (Data Client)" : "Slave (Data Server)";
        return c.Transport == Core.Capture.TransportKind.Tcp
            ? c.Role == DeviceRole.Master ? $"{role} TCP · {c.Host}:{c.Port}" : $"{role} TCP · porta {c.Port}"
            : $"{role} RTU · {c.PortName} · {c.BaudRate} {c.SerialFormat}";
    }

    /// <summary>Barra lateral (estreita): papel numa linha, conexão na outra.</summary>
    public static string DescribeTwoLines(DeviceConfig c)
    {
        string role = c.Role == DeviceRole.Master ? "Master (Data Client)" : "Slave (Data Server)";
        string link = c.Transport == Core.Capture.TransportKind.Tcp
            ? c.Role == DeviceRole.Master ? $"TCP · {c.Host}:{c.Port}" : $"TCP · porta {c.Port}"
            : $"RTU · {c.PortName} · {c.BaudRate} {c.SerialFormat}";
        return role + "\n" + link;
    }

    /// <summary>O botão de acesso rápido da barra lateral.</summary>
    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (Device.IsStarted) await Device.StopAsync();
            else await Device.StartAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _onError(this, e); }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    public void Dispose() => Device.StateChanged -= OnStateChanged;
}

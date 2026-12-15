using System.Text.Json;
using System.Text.Json.Serialization;
using ModStudio.Core.Capture;

namespace ModStudio.Core.Devices;

/// <summary>Arquivo de projeto (.modstudio): a lista de devices com polls e mapas iniciais.</summary>
public sealed class ProjectFile
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "Projeto";
    public List<DeviceConfig> Devices { get; set; } = [];

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public void Save(string path)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);   // não deixa arquivo pela metade se faltar energia
    }

    public static ProjectFile Load(string path) =>
        JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException("Arquivo de projeto vazio.");
}

/// <summary>
/// A lista de devices da barra lateral. Reúne os telegramas de todos num só evento
/// (que alimenta o analisador) e avisa mudanças de lista e de estado.
/// </summary>
public sealed class DeviceManager : IAsyncDisposable
{
    private readonly List<Device> _devices = [];

    public IReadOnlyList<Device> Devices { get { lock (_devices) return _devices.ToArray(); } }

    public event Action? DevicesChanged;
    public event Action<Device>? DeviceStateChanged;
    public event Action<Telegram>? TelegramObserved;

    public Device Add(DeviceConfig config)
    {
        var d = new Device(config);
        d.StateChanged += OnState;
        d.TelegramObserved += OnTelegram;
        lock (_devices) _devices.Add(d);
        DevicesChanged?.Invoke();
        return d;
    }

    public async Task RemoveAsync(Device d)
    {
        lock (_devices) if (!_devices.Remove(d)) return;
        d.StateChanged -= OnState;
        d.TelegramObserved -= OnTelegram;
        await d.DisposeAsync().ConfigureAwait(false);
        DevicesChanged?.Invoke();
    }

    public Device? Find(Guid id) => Devices.FirstOrDefault(d => d.Config.Id == id);

    public ProjectFile ToProject(string name) => new() { Name = name, Devices = Devices.Select(d => d.Config).ToList() };

    /// <summary>Substitui a lista pelos devices do projeto (todos começam offline).</summary>
    public async Task LoadAsync(ProjectFile project)
    {
        foreach (var d in Devices) await RemoveAsync(d).ConfigureAwait(false);
        foreach (var c in project.Devices) Add(c);
    }

    private void OnState(Device d) => DeviceStateChanged?.Invoke(d);
    private void OnTelegram(Telegram t) => TelegramObserved?.Invoke(t);

    public async ValueTask DisposeAsync()
    {
        foreach (var d in Devices) await RemoveAsync(d).ConfigureAwait(false);
    }
}

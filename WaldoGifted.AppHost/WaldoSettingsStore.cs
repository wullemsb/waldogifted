using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

/// <summary>
/// The effective "Waldo" settings: the AppHost configuration (appsettings.json, user secrets, environment) plus the
/// overrides made in the Aspire dashboard. They are mirrored into a JSON file that the services watch
/// (see WaldoGifted.Agents.WaldoLiveConfiguration), so changes apply without restarting anything.
/// </summary>
internal sealed class WaldoSettingsStore
{
    public const string SettingsFileVariable = "WALDO_SETTINGS_FILE";

    private static readonly string[] Sections = ["Agent", "Model", "Faults"];

    private readonly IConfiguration _configuration;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);
    private IDisposable? _subscription;

    public WaldoSettingsStore(IConfiguration configuration, string path)
    {
        _configuration = configuration;
        FilePath = path;
    }

    public string FilePath { get; }

    /// <summary>Raised after the effective settings changed (configuration reload or dashboard edit).</summary>
    public event Action? Changed;

    public int OverrideCount
    {
        get { lock (_lock) { return _overrides.Count; } }
    }

    public void Start()
    {
        Publish();
        _subscription = ChangeToken.OnChange(_configuration.GetReloadToken, Publish);
    }

    /// <summary>Effective non-empty values, keyed as "Section:Key" (for example "Model:Route").</summary>
    public IReadOnlyDictionary<string, string> Current()
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string section in Sections)
        {
            foreach (IConfigurationSection setting in _configuration.GetSection("Waldo").GetSection(section).GetChildren())
            {
                if (!string.IsNullOrWhiteSpace(setting.Value))
                {
                    values[$"{section}:{setting.Key}"] = setting.Value;
                }
            }
        }

        lock (_lock)
        {
            foreach (var (key, value) in _overrides)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    values.Remove(key);
                }
                else
                {
                    values[key] = value;
                }
            }
        }

        return values;
    }

    public string? Get(string key) => Current().TryGetValue(key, out string? value) ? value : null;

    /// <summary>
    /// Applies dashboard values. Only values that differ from the AppHost configuration are kept as overrides,
    /// so later appsettings.json edits still apply to everything that was not changed in the dashboard.
    /// </summary>
    public void Apply(IReadOnlyDictionary<string, string?> values)
    {
        lock (_lock)
        {
            foreach (var (key, value) in values)
            {
                string configured = Normalize(_configuration[$"Waldo:{key}"]);
                string requested = Normalize(value);
                if (string.Equals(configured, requested, StringComparison.Ordinal))
                {
                    _overrides.Remove(key);
                }
                else
                {
                    _overrides[key] = requested;
                }
            }
        }

        Publish();
    }

    public void ResetOverrides()
    {
        lock (_lock)
        {
            _overrides.Clear();
        }

        Publish();
    }

    internal string Render()
    {
        var root = new JsonObject();
        foreach (string section in Sections)
        {
            root[section] = new JsonObject();
        }

        foreach (var (key, value) in Current())
        {
            string[] parts = key.Split(':', 2);
            ((JsonObject)root[parts[0]]!)[parts[1]] = value;
        }

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private void Publish()
    {
        try
        {
            string json = Render();
            lock (_lock)
            {
                if (File.Exists(FilePath) && File.ReadAllText(FilePath) == json)
                {
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                string temp = FilePath + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, FilePath, overwrite: true);
            }

            Changed?.Invoke();
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Could not publish Waldo settings: {ex.Message}");
        }
    }

    private static string Normalize(string? value) => value?.Trim() ?? string.Empty;
}

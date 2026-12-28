using System.Text.Json;
using System.Text.Json.Serialization;
using MultiPlayer.Core.Layout;
using MultiPlayer.Core.Models;

namespace MultiPlayer.Core.Services;

public sealed class JsonSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _baseDirectory;
    private readonly string _settingsPath;
    private readonly string _presetsPath;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public JsonSettingsStore(string baseDirectory)
    {
        _baseDirectory = baseDirectory;
        Directory.CreateDirectory(_baseDirectory);
        _settingsPath = Path.Combine(_baseDirectory, "settings.json");
        _presetsPath = Path.Combine(_baseDirectory, "multiview-presets.json");
    }

    public async Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            await using var stream = File.OpenRead(_settingsPath);
            return await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, ct).ConfigureAwait(false)
                ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string tempPath = _settingsPath + ".tmp";
            await using (var stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct).ConfigureAwait(false);
            }

            File.Move(tempPath, _settingsPath, overwrite: true);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<List<MultiViewPreset>> LoadPresetsAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_presetsPath))
                return [];

            await using var stream = File.OpenRead(_presetsPath);
            return await JsonSerializer.DeserializeAsync<List<MultiViewPreset>>(stream, JsonOptions, ct).ConfigureAwait(false)
                ?? [];
        }
        catch
        {
            return [];
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SavePresetAsync(MultiViewPreset preset, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var presets = await LoadPresetsAsync(ct).ConfigureAwait(false);
        int idx = presets.FindIndex(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            presets[idx] = preset;
        else
            presets.Add(preset);

        await SavePresetsInternalAsync(presets, ct).ConfigureAwait(false);
    }

    public async Task DeletePresetAsync(string name, CancellationToken ct = default)
    {
        var presets = await LoadPresetsAsync(ct).ConfigureAwait(false);
        presets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        await SavePresetsInternalAsync(presets, ct).ConfigureAwait(false);
    }

    private async Task SavePresetsInternalAsync(List<MultiViewPreset> presets, CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string tempPath = _presetsPath + ".tmp";
            await using (var stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, presets, JsonOptions, ct).ConfigureAwait(false);
            }

            File.Move(tempPath, _presetsPath, overwrite: true);
        }
        finally
        {
            _ioLock.Release();
        }
    }
}

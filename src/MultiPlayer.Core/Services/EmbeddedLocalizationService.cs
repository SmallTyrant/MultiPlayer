using System.Reflection;
using System.Text.Json;
using MultiPlayer.Core.Abstractions;

namespace MultiPlayer.Core.Services;

public sealed class EmbeddedLocalizationService : ILocalizationService
{
    private readonly Dictionary<string, Dictionary<string, string>> _catalogs = new(StringComparer.OrdinalIgnoreCase);

    public string CurrentCulture { get; private set; } = "ko-KR";

    public EmbeddedLocalizationService(string defaultCulture = "ko-KR")
    {
        LoadEmbeddedResources();
        SetCulture(defaultCulture);
    }

    public void SetCulture(string cultureName)
    {
        if (!string.IsNullOrWhiteSpace(cultureName) && _catalogs.ContainsKey(cultureName))
        {
            CurrentCulture = cultureName;
        }
        else if (_catalogs.ContainsKey("ko-KR"))
        {
            CurrentCulture = "ko-KR";
        }
    }

    public string Get(string key, params object[] args)
    {
        string? value = null;
        if (_catalogs.TryGetValue(CurrentCulture, out var active) && active.TryGetValue(key, out var found))
        {
            value = found;
        }
        else if (_catalogs.TryGetValue("ko-KR", out var fallback) && fallback.TryGetValue(key, out var fbFound))
        {
            value = fbFound;
        }

        value ??= key;
        return args.Length > 0 ? string.Format(value, args) : value;
    }

    private void LoadEmbeddedResources()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (string resName in assembly.GetManifestResourceNames())
        {
            if (!resName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;

            // e.g. MultiPlayer.Core.Resources.Strings.ko-KR.json
            string filePart = resName[(resName.LastIndexOf("Strings.", StringComparison.OrdinalIgnoreCase) + "Strings.".Length)..];
            string culture = Path.GetFileNameWithoutExtension(filePart);

            using var stream = assembly.GetManifestResourceStream(resName);
            if (stream is null) continue;

            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            if (dict is not null)
            {
                _catalogs[culture] = dict;
            }
        }
    }
}

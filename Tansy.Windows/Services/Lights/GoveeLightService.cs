using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Lights;

// Controls Govee lights through Govee's own service (https://developer.govee.com). The list of
// lights is kept, so that a request does not have to fetch it first.
public sealed class GoveeLightService : ILightService, IDisposable
{
    private const string BaseAddress = "https://openapi.api.govee.com/router/api/v1/";
    private const string PowerInstance = "powerSwitch";
    private const string BrightnessInstance = "brightness";
    private const string ColorInstance = "colorRgb";
    private const string ColorTemperatureInstance = "colorTemperatureK";
    private static readonly TimeSpan ListLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan WaitAfterFailedList = TimeSpan.FromSeconds(30);

    private readonly GoveeKeyStore keyStore;
    private readonly HttpClient httpClient;
    private string apiKey;
    private IReadOnlyList<Light> lights = [];
    private DateTime nextRefresh = DateTime.MinValue;

    public GoveeLightService(GoveeKeyStore keyStore, HttpMessageHandler? handler = null)
    {
        this.keyStore = keyStore;
        httpClient = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(BaseAddress),
            Timeout = TimeSpan.FromSeconds(8)
        };
        apiKey = keyStore.Load();
    }

    public event EventHandler? Changed;

    public bool IsConnected => apiKey.Length > 0;

    public IReadOnlyList<string> LightNames
    {
        get
        {
            if (IsConnected && DateTime.UtcNow >= nextRefresh)
            {
                nextRefresh = DateTime.UtcNow + WaitAfterFailedList;
                _ = RefreshInBackgroundAsync();
            }

            return lights.Select(light => light.Name).ToList();
        }
    }

    public async Task ConnectAsync(string newApiKey, CancellationToken cancellationToken)
    {
        newApiKey = newApiKey.Trim();
        if (newApiKey.Length == 0 || newApiKey.Any(character => character is <= ' ' or > '~'))
        {
            throw new LightException("That doesn't look like a Govee key. Copy it again from Govee's email.");
        }

        IReadOnlyList<Light> foundLights = await FetchLightsAsync(newApiKey, cancellationToken);
        keyStore.Save(newApiKey);
        apiKey = newApiKey;
        UseLights(foundLights);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        string keyInUse = apiKey;
        IReadOnlyList<Light> foundLights = await FetchLightsAsync(keyInUse, cancellationToken);
        if (keyInUse == apiKey)
        {
            UseLights(foundLights);
        }
    }

    public void Disconnect()
    {
        keyStore.Delete();
        apiKey = "";
        lights = [];
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<string> ChangeAsync(LightChange change, CancellationToken cancellationToken)
    {
        if (!IsConnected)
        {
            throw new LightException("Your Govee lights aren't connected yet. You can add your Govee key in Settings.");
        }

        if (lights.Count == 0)
        {
            await RefreshAsync(cancellationToken);
        }

        IReadOnlyList<Light> chosenLights = FindLights(change.LightNames);
        (Light Light, string Problem)[] results = await Task.WhenAll(
            chosenLights.Select(async light => (light, await TryChangeLightAsync(light, change, cancellationToken))));

        string[] changedNames = results.Where(result => result.Problem.Length == 0).Select(result => result.Light.Name).ToArray();
        string[] problems = results.Where(result => result.Problem.Length > 0).Select(result => result.Problem).Distinct().ToArray();
        TansyWindowsLogger.Log($"GoveeLightService: {change}: {changedNames.Length} changed, {results.Length - changedNames.Length} did not.");

        string changed = changedNames.Length == 0 ? "" : $"Changed {string.Join(", ", changedNames)}.";
        return problems.Length == 0
            ? changed
            : throw new LightException($"{string.Join(" ", problems)} {changed}".Trim());
    }

    private async Task RefreshInBackgroundAsync()
    {
        try
        {
            await RefreshAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("GoveeLightService.RefreshInBackgroundAsync", exception);
        }
    }

    private void UseLights(IReadOnlyList<Light> foundLights)
    {
        lights = foundLights;
        nextRefresh = DateTime.UtcNow + ListLifetime;
        TansyWindowsLogger.Log($"GoveeLightService: found {foundLights.Count} light(s).");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private IReadOnlyList<Light> FindLights(IReadOnlyList<string> names)
    {
        if (lights.Count == 0)
        {
            throw new LightException("There are no lights I can control on your Govee account.");
        }

        List<Light> foundLights = [];
        foreach (string name in names.Select(name => name.Trim()).Where(name => name.Length > 0))
        {
            // A group would change its lights a second time.
            IReadOnlyList<Light> matches = name.Equals("all", StringComparison.OrdinalIgnoreCase)
                ? lights.Where(light => !light.IsGroup).ToList()
                : lights.Where(light => light.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
            {
                matches = lights.Where(light => light.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (matches.Count == 0)
            {
                throw new LightException($"There's no light called {name}. Your lights are {string.Join(", ", lights.Select(light => light.Name))}.");
            }

            foundLights.AddRange(matches);
        }

        return foundLights.Count > 0 ? foundLights.Distinct().ToList() : throw new LightException("Which light do you mean?");
    }

    // Returns what went wrong, or nothing when the light changed.
    private async Task<string> TryChangeLightAsync(Light light, LightChange change, CancellationToken cancellationToken)
    {
        try
        {
            await ChangeLightAsync(light, change, cancellationToken);
            return "";
        }
        catch (LightException exception)
        {
            return exception.Message;
        }
    }

    private async Task ChangeLightAsync(Light light, LightChange change, CancellationToken cancellationToken)
    {
        int? brightness = change.BrightnessPercent;
        if (change.BrightnessDelta is int delta && brightness is null && change.TurnOn != false)
        {
            (bool isOn, int currentBrightness) = await ReadBrightnessAsync(light, cancellationToken);
            if (!isOn && change.TurnOn is null)
            {
                throw new LightException($"{light.Name} is off.");
            }

            // Dimming a light never switches it off.
            brightness = Math.Clamp(currentBrightness + delta, 1, 100);
        }

        if (change.TurnOn == false || brightness <= 0)
        {
            await SendAsync(light, PowerInstance, 0, cancellationToken);
            return;
        }

        int? color = change.Color is null ? null : ParseColor(change.Color);
        if (change.TurnOn is null && brightness is null && color is null && change.ColorTemperatureKelvin is null)
        {
            throw new LightException("What should I change about the light?");
        }

        // Checked first, so that a light is not left half changed.
        LightRange? brightnessRange = brightness is null ? null : RequireRange(light, BrightnessInstance, "be dimmed");
        LightRange? temperatureRange = change.ColorTemperatureKelvin is null || color is not null
            ? null
            : RequireRange(light, ColorTemperatureInstance, "change between warm and cool white");
        if (color is not null)
        {
            RequireRange(light, ColorInstance, "change colour");
        }

        // Some lights ignore a brightness or colour while they are off.
        await SendAsync(light, PowerInstance, 1, cancellationToken);
        if (color is not null)
        {
            await SendAsync(light, ColorInstance, color.Value, cancellationToken);
        }

        if (temperatureRange is not null)
        {
            int kelvin = Math.Clamp(change.ColorTemperatureKelvin!.Value, temperatureRange.Minimum, temperatureRange.Maximum);
            await SendAsync(light, ColorTemperatureInstance, kelvin, cancellationToken);
        }

        if (brightnessRange is not null)
        {
            int value = (int)Math.Round(brightnessRange.Maximum * Math.Min(100, brightness!.Value) / 100d);
            await SendAsync(light, BrightnessInstance, Math.Max(brightnessRange.Minimum, value), cancellationToken);
        }
    }

    private static LightRange RequireRange(Light light, string instance, string ability) =>
        light.Abilities.TryGetValue(instance, out LightAbility? found)
            ? found.Range
            : throw new LightException($"{light.Name} can't {ability}.");

    private static int ParseColor(string color) =>
        int.TryParse(color.Trim().TrimStart('#'), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value)
        && value is >= 0 and <= 0xFFFFFF
            ? value
            : throw new LightException("I didn't get which colour you want.");

    private async Task SendAsync(Light light, string instance, int value, CancellationToken cancellationToken)
    {
        if (!light.Abilities.TryGetValue(instance, out LightAbility? ability))
        {
            throw new LightException($"{light.Name} can't be switched on and off.");
        }

        await RequestAsync(apiKey, HttpMethod.Post, "device/control", CreateBody(light, new JsonObject
        {
            ["type"] = ability.Type,
            ["instance"] = instance,
            ["value"] = value
        }), light.Name, cancellationToken);
    }

    private async Task<(bool IsOn, int BrightnessPercent)> ReadBrightnessAsync(Light light, CancellationToken cancellationToken)
    {
        LightRange range = RequireRange(light, BrightnessInstance, "be dimmed");
        JsonNode? reply = await RequestAsync(apiKey, HttpMethod.Post, "device/state", CreateBody(light), light.Name, cancellationToken);
        Dictionary<string, int> values = [];
        foreach (JsonNode? capability in ReadArray(reply?["payload"]?["capabilities"]))
        {
            if (ReadNumber(capability?["state"]?["value"]) is int value)
            {
                values[ReadText(capability?["instance"])] = value;
            }
        }

        if (!values.TryGetValue(BrightnessInstance, out int brightness))
        {
            throw new LightException($"I couldn't tell how bright {light.Name} is now.");
        }

        return (values.GetValueOrDefault(PowerInstance, 1) != 0, (int)Math.Round(100d * brightness / range.Maximum));
    }

    private static JsonObject CreateBody(Light light, JsonObject? capability = null)
    {
        JsonObject payload = new() { ["sku"] = light.Model, ["device"] = light.DeviceId };
        if (capability is not null)
        {
            payload["capability"] = capability;
        }

        return new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["payload"] = payload };
    }

    private async Task<IReadOnlyList<Light>> FetchLightsAsync(string key, CancellationToken cancellationToken)
    {
        JsonNode? reply = await RequestAsync(key, HttpMethod.Get, "user/devices", null, null, cancellationToken);
        List<Light> foundLights = [];
        foreach (JsonNode? device in ReadArray(reply?["data"]))
        {
            Dictionary<string, LightAbility> abilities = [];
            foreach (JsonNode? capability in ReadArray(device?["capabilities"]))
            {
                JsonNode? range = (capability?["parameters"] as JsonObject)?["range"];
                abilities[ReadText(capability?["instance"])] = new LightAbility(
                    ReadText(capability?["type"]),
                    new LightRange(ReadNumber(range?["min"]) ?? 1, Math.Max(1, ReadNumber(range?["max"]) ?? 100)));
            }

            string model = ReadText(device?["sku"]);
            string deviceId = ReadText(device?["device"]);
            // Leaves out plugs and heaters, which "turn everything off" should not touch.
            bool isLight = ReadText(device?["type"]) == "devices.types.light" || abilities.ContainsKey(ColorInstance);
            if (isLight && deviceId.Length > 0)
            {
                string name = string.Join(" ", ReadText(device?["deviceName"]).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                name = name.Length == 0 ? model : name[..Math.Min(60, name.Length)];
                foundLights.Add(new Light(deviceId, model, name, model.Contains("Group", StringComparison.OrdinalIgnoreCase), abilities));
            }
        }

        return foundLights;
    }

    private async Task<JsonNode?> RequestAsync(
        string key,
        HttpMethod method,
        string path,
        JsonObject? body,
        string? lightName,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(method, path);
        request.Headers.TryAddWithoutValidation("Govee-API-Key", key);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        HttpStatusCode status;
        string text;
        try
        {
            using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken);
            status = response.StatusCode;
            text = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            TansyWindowsLogger.LogException($"GoveeLightService {path}", exception);
            throw new LightException("I couldn't reach Govee. Check the internet connection.");
        }

        JsonNode? reply = null;
        try
        {
            reply = text.Length == 0 ? null : JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            // Handled below by the status.
        }

        // Govee also reports problems inside a reply that arrived normally.
        int code = (int)status is >= 200 and < 300 ? ReadNumber((reply as JsonObject)?["code"]) ?? 200 : (int)status;
        bool isMissingList = method == HttpMethod.Get && (reply as JsonObject)?["data"] is not JsonArray;
        if (code == 200 && !isMissingList)
        {
            return reply;
        }

        string detail = ReadText((reply as JsonObject)?["message"] ?? (reply as JsonObject)?["msg"]);
        TansyWindowsLogger.Log($"GoveeLightService: {path} failed with {code}: {detail[..Math.Min(150, detail.Length)]}");
        throw new LightException(code switch
        {
            401 or 403 => "Govee didn't accept your key.",
            429 => "Govee is getting too many requests. Try again in a minute.",
            _ => lightName is null ? "Govee couldn't list your lights just now. Try again in a minute." : $"{lightName} didn't respond."
        });
    }

    private static IEnumerable<JsonNode?> ReadArray(JsonNode? node) => node as JsonArray ?? [];

    private static string ReadText(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : "";

    private static int? ReadNumber(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out double number) ? (int)Math.Round(number) : null;

    public void Dispose() => httpClient.Dispose();

    private sealed record Light(string DeviceId, string Model, string Name, bool IsGroup, IReadOnlyDictionary<string, LightAbility> Abilities);

    private sealed record LightAbility(string Type, LightRange Range);

    private sealed record LightRange(int Minimum, int Maximum);
}

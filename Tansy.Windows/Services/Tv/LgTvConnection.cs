using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tansy.Windows.Contracts;

namespace Tansy.Windows.Services.Tv;

// One conversation with an LG webOS television. Requests go one at a time.
internal sealed class LgTvConnection : IDisposable
{
    private const int LargestReply = 4 * 1024 * 1024;
    private const int LargestPicture = 20 * 1024 * 1024;
    private static readonly TimeSpan ConnectTime = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ReplyTime = TimeSpan.FromSeconds(8);
    private static readonly HttpClient PictureClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = LargestPicture
    };

    // What the television asks the user to allow.
    private static readonly string[] Permissions =
    [
        "LAUNCH", "LAUNCH_WEBAPP", "CLOSE", "CONTROL_AUDIO", "CONTROL_DISPLAY", "CONTROL_POWER",
        "CONTROL_INPUT_MEDIA_PLAYBACK", "CONTROL_INPUT_TV", "CONTROL_INPUT_TEXT", "CONTROL_INPUT_JOYSTICK",
        "CONTROL_MOUSE_AND_KEYBOARD", "READ_INSTALLED_APPS", "READ_RUNNING_APPS", "READ_APP_STATUS",
        "READ_INPUT_DEVICE_LIST", "WRITE_NOTIFICATION_TOAST"
    ];

    private readonly string address;
    private readonly ClientWebSocket socket = new();
    private ClientWebSocket? remoteControl;
    private int requestCount;

    private LgTvConnection(string address) => this.address = address;

    // Null when nothing answers there.
    public static async Task<LgTvConnection?> TryOpenAsync(string address, int port, CancellationToken cancellationToken)
    {
        LgTvConnection connection = new(address);
        try
        {
            await OpenAsync(connection.socket, new Uri($"ws://{address}:{port}"), cancellationToken);
            return connection;
        }
        catch (Exception exception) when (IsLostConnection(exception, cancellationToken))
        {
            connection.Dispose();
            return null;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // Returns the key to use next time. With a key the television already knows, it does not ask the user.
    // Pass mayAskUser false for work in the background, which must never put a question on the screen again and again.
    public async Task<string> RegisterAsync(string accessKey, TimeSpan patience, CancellationToken cancellationToken, bool mayAskUser = true)
    {
        JsonObject payload = new()
        {
            ["forcePairing"] = false,
            ["pairingType"] = "PROMPT",
            ["manifest"] = new JsonObject
            {
                ["manifestVersion"] = 1,
                ["appVersion"] = "1.0",
                ["permissions"] = new JsonArray(Permissions.Select(permission => (JsonNode?)JsonValue.Create(permission)).ToArray())
            }
        };
        if (accessKey.Length > 0)
        {
            payload["client-key"] = accessKey;
        }

        await SendAsync(socket, new JsonObject { ["type"] = "register", ["id"] = "register", ["payload"] = payload }.ToJsonString(), cancellationToken);
        DateTime deadline = DateTime.UtcNow + patience;
        while (true)
        {
            TimeSpan timeLeft = deadline - DateTime.UtcNow;
            JsonNode? reply = timeLeft > TimeSpan.Zero ? await ReceiveAsync(timeLeft, cancellationToken) : null;
            switch (ReadText(reply?["type"]))
            {
                case "registered":
                    return ReadText(reply?["payload"]?["client-key"]) is { Length: > 0 } key ? key : accessKey;
                case "response" when !mayAskUser:
                    throw new TvPairingLostException();
                case "error" when !mayAskUser:
                    throw new TvPairingLostException();
                case "error":
                    throw new TvException("The TV didn't accept Tansy. Try connecting it again in Settings.");
                case "" when reply is null:
                    throw new TvException("Nobody accepted the message on the TV. If Tansy used to work there, connect it again in Settings.");
            }
        }
    }

    public async Task<JsonNode?> RequestAsync(string path, JsonObject? payload, CancellationToken cancellationToken, TimeSpan? patience = null)
    {
        requestCount += 1;
        string id = $"request{requestCount}";
        await SendAsync(
            socket,
            new JsonObject { ["type"] = "request", ["id"] = id, ["uri"] = $"ssap://{path}", ["payload"] = payload ?? [] }.ToJsonString(),
            cancellationToken);
        DateTime deadline = DateTime.UtcNow + (patience ?? ReplyTime);
        while (true)
        {
            TimeSpan timeLeft = deadline - DateTime.UtcNow;
            JsonNode? reply = timeLeft > TimeSpan.Zero ? await ReceiveAsync(timeLeft, cancellationToken) : null;
            if (reply is null)
            {
                throw new TvException("The TV stopped answering.");
            }
            if (ReadText(reply["id"]) != id)
            {
                continue;
            }

            JsonNode? result = reply["payload"];
            bool wasRefused = ReadText(reply["type"]) == "error" || (result?["returnValue"] is JsonValue value && value.TryGetValue(out bool isGood) && !isGood);
            return wasRefused ? throw new TvRequestException(path, ReadText(reply["error"])) : result;
        }
    }

    // Presses a button as the remote control would, such as ENTER.
    public async Task PressAsync(string button, CancellationToken cancellationToken)
    {
        if (remoteControl is null)
        {
            JsonNode? reply = await RequestAsync("com.webos.service.networkinput/getPointerInputSocket", null, cancellationToken);
            if (!Uri.TryCreate(ReadText(reply?["socketPath"]), UriKind.Absolute, out Uri? path) || path.Scheme != "ws" || path.Host != address)
            {
                throw new TvException("The TV doesn't let me press buttons.");
            }

            ClientWebSocket openedSocket = new();
            try
            {
                await OpenAsync(openedSocket, path, cancellationToken);
            }
            catch (Exception exception) when (IsLostConnection(exception, cancellationToken))
            {
                openedSocket.Dispose();
                throw new TvException("The TV doesn't let me press buttons.");
            }
            remoteControl = openedSocket;
        }

        await SendAsync(remoteControl, $"type:button\nname:{button}\n\n", cancellationToken);
    }

    // What is on the television right now. Null when it does not say, which some apps do not allow.
    public async Task<byte[]?> TakePictureAsync(CancellationToken cancellationToken)
    {
        try
        {
            JsonNode? reply = await RequestAsync("tv/executeOneShot", null, cancellationToken);
            return Uri.TryCreate(ReadText(reply?["imageUri"]), UriKind.Absolute, out Uri? picture) && picture.Scheme == "http" && picture.Host == address
                ? await PictureClient.GetByteArrayAsync(picture, cancellationToken)
                : null;
        }
        catch (Exception exception) when (exception is TvRequestException || (exception is not TvException && IsLostConnection(exception, cancellationToken)))
        {
            return null;
        }
    }

    public static string ReadText(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : "";

    private static async Task OpenAsync(ClientWebSocket openingSocket, Uri uri, CancellationToken cancellationToken)
    {
        openingSocket.Options.Proxy = null;
        using CancellationTokenSource timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeLimit.CancelAfter(ConnectTime);
        await openingSocket.ConnectAsync(uri, timeLimit.Token);
    }

    private static async Task SendAsync(ClientWebSocket openSocket, string text, CancellationToken cancellationToken)
    {
        try
        {
            await openSocket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
        }
        catch (Exception exception) when (IsLostConnection(exception, cancellationToken))
        {
            throw new TvException("I lost the connection to the TV.");
        }
    }

    // Null when nothing came in time. The connection cannot be used after that.
    private async Task<JsonNode?> ReceiveAsync(TimeSpan patience, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeLimit.CancelAfter(patience);
        using MemoryStream message = new();
        byte[] buffer = new byte[16384];
        try
        {
            while (true)
            {
                WebSocketReceiveResult part = await socket.ReceiveAsync(buffer, timeLimit.Token);
                if (part.MessageType == WebSocketMessageType.Close || message.Length + part.Count > LargestReply)
                {
                    throw new TvException("I lost the connection to the TV.");
                }

                message.Write(buffer, 0, part.Count);
                if (part.EndOfMessage)
                {
                    return JsonNode.Parse(message.ToArray());
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is WebSocketException or IOException or JsonException)
        {
            throw new TvException("I lost the connection to the TV.");
        }
    }

    private static bool IsLostConnection(Exception exception, CancellationToken cancellationToken) =>
        exception is WebSocketException or HttpRequestException or IOException or InvalidOperationException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    public void Dispose()
    {
        remoteControl?.Dispose();
        socket.Dispose();
    }
}

// The television no longer knows Tansy.
internal sealed class TvPairingLostException() : Exception("The TV no longer knows Tansy.");

// The television is there, but did not do what was asked.
internal sealed class TvRequestException(string path, string detail) : Exception($"{path}: {detail}");

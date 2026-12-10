using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MovieManager.Modules.Media.Services;

public sealed record RemotePlaybackSnapshot(
    string Title,
    bool IsPlaying,
    double PositionSeconds,
    double DurationSeconds,
    double Volume,
    DateTimeOffset UpdatedUtc);

public sealed record RemoteCommand(string Action, double? Value = null);
public sealed record WatchPartyMessage(string User, string Text, DateTimeOffset SentUtc);
public sealed record WatchPartyParticipant(string Name, DateTimeOffset JoinedUtc, DateTimeOffset LastSeenUtc);

/// <summary>
/// Small, dependency-free HTTP server for trusted home-LAN remote control.
/// It intentionally exposes only a narrow command allow-list and uses a one-time pairing PIN.
/// </summary>
public sealed class LanWatchPartyServer : IAsyncDisposable
{
    private const int MaxRequestBytes = 32 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly Func<CancellationToken, Task<RemotePlaybackSnapshot>> _getSnapshot;
    private readonly Func<RemoteCommand, CancellationToken, Task> _executeCommand;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<string, WatchPartyParticipant> _participants = new();
    private readonly ConcurrentDictionary<string, int> _pairingFailures = new();
    private readonly ConcurrentQueue<WatchPartyMessage> _messages = new();
    private readonly string _pairingPin;
    private readonly string _roomCode;
    private Task? _acceptLoop;
    private bool _disposed;

    public int Port { get; }
    public string PairingPin => _pairingPin;
    public string RoomCode => _roomCode;
    public IReadOnlyList<string> AccessUrls { get; }

    public LanWatchPartyServer(
        Func<CancellationToken, Task<RemotePlaybackSnapshot>> getSnapshot,
        Func<RemoteCommand, CancellationToken, Task> executeCommand)
    {
        _getSnapshot = getSnapshot ?? throw new ArgumentNullException(nameof(getSnapshot));
        _executeCommand = executeCommand ?? throw new ArgumentNullException(nameof(executeCommand));
        _pairingPin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        _roomCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(2));
        _listener = new TcpListener(IPAddress.Any, 0);
        _listener.Start(16);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        AccessUrls = GetLocalAddresses().Select(address => $"http://{address}:{Port}/").ToArray();
        _acceptLoop = AcceptLoopAsync(_shutdown.Token);
    }

    private static IEnumerable<string> GetLocalAddresses()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            foreach (var address in adapter.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address.Address) &&
                    !address.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    yield return address.Address.ToString();
            }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (ct.IsCancellationRequested) { break; }

            _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverToken)
    {
        using (client)
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(serverToken))
        {
            linked.CancelAfter(TimeSpan.FromSeconds(15));
            var ct = linked.Token;
            try
            {
                client.NoDelay = true;
                await using var stream = client.GetStream();
                var requestBytes = await ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
                if (requestBytes is null) return;
                var headerEnd = FindHeaderEnd(requestBytes);
                if (headerEnd < 0) { await WriteResponseAsync(stream, 400, "Bad Request", "text/plain", "Bad request", ct); return; }
                var headerText = Encoding.ASCII.GetString(requestBytes, 0, headerEnd);
                var headerLines = headerText.Split("\r\n", StringSplitOptions.None);
                var parts = headerLines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) { await WriteResponseAsync(stream, 400, "Bad Request", "text/plain", "Bad request", ct); return; }
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var headerLine in headerLines.Skip(1))
                {
                    var separator = headerLine.IndexOf(':');
                    if (separator > 0) headers[headerLine[..separator].Trim()] = headerLine[(separator + 1)..].Trim();
                }

                var method = parts[0].ToUpperInvariant();
                var target = parts[1];
                var queryIndex = target.IndexOf('?');
                var path = queryIndex >= 0 ? target[..queryIndex] : target;
                var query = ParseQuery(queryIndex >= 0 ? target[(queryIndex + 1)..] : string.Empty);
                var contentLength = headers.TryGetValue("Content-Length", out var lengthText) && int.TryParse(lengthText, out var length) ? length : 0;
                if (contentLength < 0 || contentLength > MaxRequestBytes)
                { await WriteResponseAsync(stream, 413, "Payload Too Large", "text/plain", "Request too large", ct); return; }
                var bodyOffset = headerEnd + 4;
                var availableBody = requestBytes.Length - bodyOffset;
                if (availableBody < contentLength)
                { await WriteResponseAsync(stream, 400, "Bad Request", "text/plain", "Incomplete request body", ct); return; }
                var body = contentLength == 0 ? string.Empty : Encoding.UTF8.GetString(requestBytes, bodyOffset, contentLength);
                if (method == "OPTIONS")
                { await WriteResponseAsync(stream, 204, "No Content", "text/plain", string.Empty, ct); return; }

                if (method == "GET" && path == "/")
                { await WriteResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", RemotePage, ct); return; }

                if (method == "POST" && path == "/api/pair")
                {
                    using var document = JsonDocument.Parse(body);
                    var root = document.RootElement;
                    var pin = root.TryGetProperty("pin", out var pinValue) ? pinValue.GetString() : null;
                    var name = root.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
                    var remoteAddress = client.Client.RemoteEndPoint is IPEndPoint remoteEndpoint ? remoteEndpoint.Address.ToString() : "unknown";
                    var failures = _pairingFailures.GetOrAdd(remoteAddress, 0);
                    if (failures >= 8)
                    { await WriteJsonAsync(stream, 429, new { error = "Too many pairing attempts. Close and reopen the room to generate a new PIN." }, ct); return; }
                    if (!string.Equals(pin, _pairingPin, StringComparison.Ordinal))
                    {
                        _pairingFailures.AddOrUpdate(remoteAddress, 1, (_, current) => current + 1);
                        await WriteJsonAsync(stream, 401, new { error = "Invalid pairing code." }, ct);
                        return;
                    }
                    _pairingFailures.TryRemove(remoteAddress, out _);
                    var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                    var safeName = CleanText(name, 24);
                    if (string.IsNullOrWhiteSpace(safeName)) safeName = "Guest";
                    var joinedUtc = DateTimeOffset.UtcNow;
                    _participants[token] = new WatchPartyParticipant(safeName, joinedUtc, joinedUtc);
                    await WriteJsonAsync(stream, 200, new { token, room = _roomCode, name = safeName }, ct);
                    return;
                }

                if (!TryAuthorize(headers, query, out var authorizedToken))
                { await WriteJsonAsync(stream, 401, new { error = "Pair this device first." }, ct); return; }

                RemoveInactiveParticipants();
                if (!_participants.ContainsKey(authorizedToken!))
                { await WriteJsonAsync(stream, 401, new { error = "This pairing has expired. Join the room again." }, ct); return; }
                TouchParticipant(authorizedToken!);
                if (method == "GET" && path == "/api/state")
                {
                    var snapshot = await _getSnapshot(ct).ConfigureAwait(false);
                    var messages = _messages.ToArray().TakeLast(40).ToArray();
                    await WriteJsonAsync(stream, 200, new
                    {
                        room = _roomCode,
                        playback = snapshot,
                        participants = _participants.Values.OrderBy(x => x.JoinedUtc).ToArray(),
                        messages
                    }, ct);
                    return;
                }

                if (method == "POST" && path == "/api/command")
                {
                    using var document = JsonDocument.Parse(body);
                    var root = document.RootElement;
                    var action = root.TryGetProperty("action", out var actionValue) ? actionValue.GetString() : null;
                    double? value = root.TryGetProperty("value", out var valueElement) && valueElement.ValueKind == JsonValueKind.Number
                        ? valueElement.GetDouble() : null;
                    if (!IsAllowedCommand(action, value))
                    { await WriteJsonAsync(stream, 400, new { error = "Unsupported command or value." }, ct); return; }
                    await _executeCommand(new RemoteCommand(action!, value), ct).ConfigureAwait(false);
                    await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                    return;
                }

                if (method == "POST" && path == "/api/chat")
                {
                    using var document = JsonDocument.Parse(body);
                    var text = document.RootElement.TryGetProperty("text", out var textElement) ? CleanText(textElement.GetString(), 300) : string.Empty;
                    if (string.IsNullOrWhiteSpace(text))
                    { await WriteJsonAsync(stream, 400, new { error = "Message cannot be empty." }, ct); return; }
                    var participant = _participants.TryGetValue(authorizedToken!, out var found) ? found : new WatchPartyParticipant("Guest", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
                    _messages.Enqueue(new WatchPartyMessage(participant.Name, text, DateTimeOffset.UtcNow));
                    while (_messages.Count > 100) _messages.TryDequeue(out _);
                    await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                    return;
                }

                await WriteResponseAsync(stream, 404, "Not Found", "text/plain", "Not found", ct);
            }
            catch (OperationCanceledException) { }
            catch (JsonException)
            {
                try { await WriteResponseAsync(client.GetStream(), 400, "Bad Request", "text/plain", "Invalid JSON", CancellationToken.None); } catch { }
            }
            catch (IOException) { }
            catch (Exception ex)
            {
                try { await WriteJsonAsync(client.GetStream(), 500, new { error = CleanText(ex.Message, 180) }, CancellationToken.None); } catch { }
            }
        }
    }

    private void TouchParticipant(string token)
    {
        if (!_participants.TryGetValue(token, out var participant)) return;
        _participants.TryUpdate(token, participant with { LastSeenUtc = DateTimeOffset.UtcNow }, participant);
    }

    private void RemoveInactiveParticipants()
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-2);
        foreach (var item in _participants)
            if (item.Value.LastSeenUtc < cutoff)
                _participants.TryRemove(item.Key, out _);
    }

    private bool TryAuthorize(Dictionary<string, string> headers, Dictionary<string, string> query, out string? token)
    {
        token = null;
        if (headers.TryGetValue("Authorization", out var authorization) && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            token = authorization[7..].Trim();
        else if (query.TryGetValue("token", out var queryToken)) token = queryToken;
        return !string.IsNullOrWhiteSpace(token) && _participants.ContainsKey(token);
    }

    private static bool IsAllowedCommand(string? action, double? value) => action switch
    {
        "togglePause" or "play" or "pause" => value is null,
        "seek" => value is >= -3600 and <= 3600,
        "seekTo" => value is >= 0 and <= 86400,
        "volume" => value is >= 0 and <= 100,
        _ => false
    };

    private static async Task<byte[]?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        var headerEnd = -1;
        while (buffer.Length < 16 * 1024)
        {
            var read = await stream.ReadAsync(one.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) return null;
            buffer.WriteByte(one[0]);
            var data = buffer.GetBuffer();
            var length = (int)buffer.Length;
            if (length >= 4 && data[length - 4] == 13 && data[length - 3] == 10 && data[length - 2] == 13 && data[length - 1] == 10)
            { headerEnd = length - 4; break; }
        }
        if (headerEnd < 0) return buffer.ToArray();

        var headers = Encoding.ASCII.GetString(buffer.GetBuffer(), 0, headerEnd).Split("\r\n", StringSplitOptions.None);
        var contentLength = 0;
        foreach (var header in headers.Skip(1))
        {
            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                int.TryParse(header[(header.IndexOf(':') + 1)..].Trim(), out contentLength);
        }
        if (contentLength < 0 || contentLength > MaxRequestBytes) return buffer.ToArray();
        var bodyRemaining = contentLength;
        while (bodyRemaining > 0)
        {
            var chunk = new byte[Math.Min(bodyRemaining, 8192)];
            var read = await stream.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) break;
            buffer.Write(chunk, 0, read);
            bodyRemaining -= read;
        }
        return buffer.ToArray();
    }

    private static int FindHeaderEnd(byte[] bytes)
    {
        for (var i = 0; i <= bytes.Length - 4; i++)
            if (bytes[i] == 13 && bytes[i + 1] == 10 && bytes[i + 2] == 13 && bytes[i + 3] == 10) return i;
        return -1;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('=', 2);
            result[Uri.UnescapeDataString(pair[0].Replace('+', ' '))] = pair.Length > 1
                ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : string.Empty;
        }
        return result;
    }

    private static string CleanText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var cleaned = new string(value.Where(c => !char.IsControl(c) || c == '\n' || c == '\t').ToArray()).Trim();
        return cleaned.Length <= maxLength ? cleaned : cleaned[..maxLength];
    }

    private static async Task WriteJsonAsync(NetworkStream stream, int status, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var reason = status switch { 200 => "OK", 401 => "Unauthorized", 429 => "Too Many Requests", 413 => "Payload Too Large", _ => "Bad Request" };
        await WriteResponseAsync(stream, status, reason,
            "application/json; charset=utf-8", json, ct).ConfigureAwait(false);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int status, string reason, string contentType, string body, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'self' 'unsafe-inline'; connect-src 'self'; img-src 'self' data:;\r\n\r\n");
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        if (bytes.Length > 0) await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch { }
        }
        _participants.Clear();
        _pairingFailures.Clear();
        _shutdown.Dispose();
    }

    private const string RemotePage = """
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="theme-color" content="#111827"><title>MovieManager Remote</title>
<style>
:root{color-scheme:dark;font-family:system-ui,-apple-system,Segoe UI,sans-serif;background:#0b1020;color:#f3f4f6}*{box-sizing:border-box}body{margin:0;padding:18px;max-width:620px;margin-inline:auto}.card{background:#151d31;border:1px solid #29344d;border-radius:16px;padding:16px;margin:12px 0}h1{font-size:23px;margin:4px 0}small,.muted{color:#aab5ca}.title{font-size:18px;font-weight:650;margin:10px 0}.row{display:flex;gap:10px;align-items:center;flex-wrap:wrap}button{border:0;border-radius:12px;padding:13px 16px;background:#34466b;color:white;font-size:16px;min-width:65px}button.primary{background:#6654d9}input{background:#0c1427;border:1px solid #3b4964;color:white;border-radius:10px;padding:12px;font-size:16px;min-width:0;flex:1}input[type=range]{width:100%;padding:0}#controls button{flex:1}#progress{width:100%}#chatlog{height:180px;overflow:auto;font-size:14px}.msg{padding:5px 0;border-bottom:1px solid #26324a}.hidden{display:none}.pill{display:inline-block;padding:4px 9px;background:#263653;border-radius:99px;font-size:12px}.time{display:flex;justify-content:space-between;font-size:12px;color:#aab5ca}</style></head>
<body><h1>🎬 MovieManager Remote</h1><div class="muted">Local network remote · Shared host playback room</div>
<div id="pair" class="card"><div class="title">Join watch room</div><p class="muted">Enter the temporary pairing code shown in MovieManager.</p><div class="row"><input id="name" maxlength="24" placeholder="Your name" value="Guest"><input id="pin" inputmode="numeric" maxlength="6" placeholder="6-digit code"></div><button class="primary" style="width:100%;margin-top:10px" onclick="pair()">Pair device</button><div id="pairerror" class="muted"></div></div>
<div id="app" class="hidden"><div class="card"><div class="row" style="justify-content:space-between"><span class="pill" id="room"></span><span class="pill" id="status">Connecting…</span></div><div class="title" id="movie">No active title</div><div class="time"><span id="current">00:00</span><span id="total">00:00</span></div><input id="progress" type="range" min="0" max="1000" value="0" oninput="previewSeek(this.value)" onchange="seekTo(this.value)"></div>
<div class="card" id="controls"><div class="row"><button onclick="cmd('seek',-30)">−30s</button><button class="primary" onclick="cmd('togglePause')">▶ / ⏸</button><button onclick="cmd('seek',30)">+30s</button></div><div style="margin-top:16px">Volume <span id="voltext">—</span><input type="range" min="0" max="100" value="50" onchange="cmd('volume',Number(this.value))"></div></div>
<div class="card"><div class="title">Watch party · <span id="members">1</span> connected</div><div class="muted" id="people"></div><div class="title" style="font-size:16px">Room chat</div><div id="chatlog"></div><div class="row"><input id="chattext" maxlength="300" placeholder="Say something…"><button onclick="sendChat()">Send</button></div></div></div>
<script>
let token='',duration=0,seekTimer=0,lastMessages='';const $=id=>document.getElementById(id);const fmt=s=>{s=Math.max(0,Math.floor(s||0));return String(Math.floor(s/60)).padStart(2,'0')+':'+String(s%60).padStart(2,'0')};
async function pair(){try{const r=await fetch('/api/pair',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({pin:$('pin').value,name:$('name').value})});const d=await r.json();if(!r.ok)throw Error(d.error||'Pairing failed');token=d.token;sessionStorage.setItem('mm-token',token);$('pair').classList.add('hidden');$('app').classList.remove('hidden');poll()}catch(e){$('pairerror').textContent=e.message}}
async function api(path,body){const options={headers:{Authorization:'Bearer '+token}};if(body){options.method='POST';options.headers['Content-Type']='application/json';options.body=JSON.stringify(body)}const r=await fetch(path,options);const d=await r.json();if(!r.ok)throw Error(d.error||'Request failed');return d}
async function cmd(action,value){try{await api('/api/command',{action,value})}catch(e){$('status').textContent=e.message}}
function previewSeek(v){$('current').textContent=fmt(Number(v)/1000*duration)}async function seekTo(v){await cmd('seekTo',Number(v)/1000*duration)}
async function sendChat(){const text=$('chattext').value.trim();if(!text)return;$('chattext').value='';try{await api('/api/chat',{text});await poll()}catch(e){$('status').textContent=e.message}}
async function poll(){if(!token)return;try{const d=await api('/api/state');const p=d.playback;duration=p.durationSeconds||0;$('movie').textContent=p.title||'No active title';$('status').textContent=p.isPlaying?'Playing':'Paused';$('current').textContent=fmt(p.positionSeconds);$('total').textContent=fmt(duration);if(document.activeElement!==$('progress'))$('progress').value=duration?Math.round(p.positionSeconds/duration*1000):0;$('voltext').textContent=Math.round(p.volume)+'%';$('room').textContent='ROOM '+d.room;$('members').textContent=d.participants.length;$('people').textContent=d.participants.map(x=>x.name).join(' · ');const messages=JSON.stringify(d.messages);if(messages!==lastMessages){lastMessages=messages;$('chatlog').innerHTML='';for(const m of d.messages){const div=document.createElement('div');div.className='msg';const b=document.createElement('b');b.textContent=m.user+': ';div.append(b,document.createTextNode(m.text));$('chatlog').append(div)}$('chatlog').scrollTop=$('chatlog').scrollHeight}}catch(e){$('status').textContent=e.message}finally{setTimeout(poll,1200)}}
const saved=sessionStorage.getItem('mm-token');if(saved){token=saved;$('pair').classList.add('hidden');$('app').classList.remove('hidden');poll()}
</script></body></html>
""";
}

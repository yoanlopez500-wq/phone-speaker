// PhoneSpeaker — convierte el teléfono en bocina inalámbrica de la PC.
// Servidor: captura el audio del sistema (WASAPI loopback en Windows) y lo
// transmite por WebSocket en PCM 16-bit; el teléfono solo abre una página web.
// Sin anuncios, sin cuentas, sin límite de tiempo. Gratis y open source.
//
// Uso: PhoneSpeaker.exe [--port 8080] [--test-tone]
//   --test-tone: en vez de capturar audio real, emite un tono de 440 Hz
//                (para probar la transmisión sin depender de WASAPI).
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using NAudio.Wave;

var port = 8080;
var testTone = false;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out var p)) port = p;
    if (args[i] == "--test-tone") testTone = true;
}

const int sampleRate = 48000;
const int channels = 2;
const int frameMs = 20;
var frameBytes = sampleRate * channels * 2 * frameMs / 1000; // 3840 bytes a 48 kHz estéreo

// Canal acotado: si el envío se atrasa, se descartan los cuadros viejos
// en vez de acumular retraso (DropOldest).
var frames = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(50)
{
    FullMode = BoundedChannelFullMode.DropOldest,
    SingleReader = true,
    SingleWriter = false
});
var clients = new System.Collections.Concurrent.ConcurrentDictionary<Guid, ClientConn>();

// ---------- Fuente de audio ----------
WasapiLoopbackCapture? capture = null;
if (testTone)
{
    Console.WriteLine("Modo prueba: emitiendo tono de 440 Hz (sin capturar audio real).");
    _ = Task.Run(async () =>
    {
        var phase = 0.0;
        var step = 2 * Math.PI * 440 / sampleRate;
        var samplesPerFrame = sampleRate * frameMs / 1000;
        var frame = new byte[frameBytes];
        while (true)
        {
            for (var n = 0; n < samplesPerFrame; n++)
            {
                var s = (short)(Math.Sin(phase) * 12000);
                phase += step;
                frame[n * 4] = (byte)(s & 0xFF);
                frame[n * 4 + 1] = (byte)((s >> 8) & 0xFF);
                frame[n * 4 + 2] = (byte)(s & 0xFF);
                frame[n * 4 + 3] = (byte)((s >> 8) & 0xFF);
            }
            frames.Writer.TryWrite((byte[])frame.Clone());
            await Task.Delay(frameMs);
        }
    });
}
else
{
    try
    {
        capture = new WasapiLoopbackCapture();
        var fmt = capture.WaveFormat;
        Console.WriteLine($"Dispositivo de captura: {fmt.SampleRate} Hz, {fmt.Channels} canales, {fmt.Encoding}");
        var acc = new List<byte>();
        capture.DataAvailable += (_, e) =>
        {
            var bytes = ConvertToPcm16(e.Buffer, e.BytesRecorded, fmt);
            if (bytes == null) return;
            acc.AddRange(bytes);
            while (acc.Count >= frameBytes)
            {
                var frame = acc.GetRange(0, frameBytes).ToArray();
                acc.RemoveRange(0, frameBytes);
                frames.Writer.TryWrite(frame);
            }
        };
        capture.RecordingStopped += (_, _) => Console.WriteLine("Captura detenida.");
        capture.StartRecording();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"No se pudo iniciar la captura de audio: {ex.Message}");
        Console.WriteLine("Prueba con --test-tone para verificar la transmisión.");
        return;
    }
}

// Convierte el búfer de WASAPI (float32 o PCM16) a PCM 16-bit estéreo 48 kHz.
// Si el dispositivo no está a 48 kHz, se re-muestrea de forma simple
// (lineal) para que el cliente siempre reciba 48 kHz.
static byte[]? ConvertToPcm16(byte[] buffer, int bytesRecorded, WaveFormat fmt)
{
    var out16 = new List<byte>(bytesRecorded * 2);
    if (fmt.Encoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32)
    {
        var samples = bytesRecorded / 4;
        var srcRate = fmt.SampleRate;
        var srcChannels = fmt.Channels;
        for (var i = 0; i < samples; i++)
        {
            var f = BitConverter.ToSingle(buffer, i * 4);
            if (f > 1f) f = 1f; else if (f < -1f) f = -1f;
            var s = (short)(f * 32767);
            out16.Add((byte)(s & 0xFF));
            out16.Add((byte)((s >> 8) & 0xFF));
        }
        // Re-muestreo simple a 48 kHz si hace falta (solo si el origen es estéreo).
        if (srcRate != 48000 && srcChannels == 2)
            return Resample48k(out16.ToArray(), srcRate);
        return out16.ToArray();
    }
    if (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.BitsPerSample == 16)
    {
        var data = new byte[bytesRecorded];
        Array.Copy(buffer, data, bytesRecorded);
        if (fmt.SampleRate != 48000 && fmt.Channels == 2)
            return Resample48k(data, fmt.SampleRate);
        return data;
    }
    Console.WriteLine($"Formato de audio no soportado: {fmt.Encoding} {fmt.BitsPerSample} bits.");
    return null;
}

static byte[] Resample48k(byte[] pcm16, int srcRate)
{
    // Re-muestreo lineal estéreo 16-bit: suficiente para voz y video.
    var srcFrames = pcm16.Length / 4;
    var dstFrames = (int)((long)srcFrames * 48000 / srcRate);
    var dst = new byte[dstFrames * 4];
    for (var d = 0; d < dstFrames; d++)
    {
        var pos = (double)d * srcRate / 48000;
        var i0 = (int)pos;
        var frac = pos - i0;
        var i1 = Math.Min(i0 + 1, srcFrames - 1);
        for (var ch = 0; ch < 2; ch++)
        {
            var s0 = BitConverter.ToInt16(pcm16, (i0 * 2 + ch) * 2);
            var s1 = BitConverter.ToInt16(pcm16, (i1 * 2 + ch) * 2);
            var s = (short)(s0 + (s1 - s0) * frac);
            dst[(d * 2 + ch) * 2] = (byte)(s & 0xFF);
            dst[(d * 2 + ch) * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
    }
    return dst;
}

// ---------- Envío a los clientes ----------
_ = Task.Run(async () =>
{
    await foreach (var frame in frames.Reader.ReadAllAsync())
    {
        var dead = new List<Guid>();
        foreach (var (id, conn) in clients)
        {
            try
            {
                if (conn.Ws.State != WebSocketState.Open) { dead.Add(id); continue; }
                await conn.SendLock.WaitAsync();
                try
                {
                    if (conn.Closing || conn.Ws.State != WebSocketState.Open) { dead.Add(id); continue; }
                    await conn.Ws.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, CancellationToken.None);
                }
                finally { conn.SendLock.Release(); }
            }
            catch { dead.Add(id); }
        }
        foreach (var id in dead) clients.TryRemove(id, out _);
    }
});

// ---------- Servidor web ----------
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
var app = builder.Build();
app.UseWebSockets();

app.MapGet("/", () => Results.Content(PlayerHtml.Page, "text/html; charset=utf-8"));
app.MapGet("/health", () => Results.Text("ok"));

app.Map("/ws", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    var id = Guid.NewGuid();
    var conn = new ClientConn { Ws = ws };
    // La cabecera se envía antes de registrar al cliente: así ningún
    // cuadro de audio se puede colar antes que ella ni pisar su envío.
    var header = JsonSerializer.Serialize(new { type = "format", sampleRate, channels });
    await ws.SendAsync(Encoding.UTF8.GetBytes(header), WebSocketMessageType.Text, true, CancellationToken.None);
    clients[id] = conn;
    Console.WriteLine($"Teléfono conectado ({clients.Count} en total).");
    var buf = new byte[1024];
    try
    {
        while (ws.State == WebSocketState.Open)
        {
            var r = await ws.ReceiveAsync(buf, CancellationToken.None);
            if (r.MessageType == WebSocketMessageType.Close)
            {
                conn.Closing = true;
                clients.TryRemove(id, out _);
                await conn.SendLock.WaitAsync();
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None); }
                finally { conn.SendLock.Release(); }
                break;
            }
        }
    }
    catch { /* el cliente se fue */ }
    clients.TryRemove(id, out _);
    Console.WriteLine($"Teléfono desconectado ({clients.Count} en total).");
});

Console.WriteLine();
Console.WriteLine("=== Teléfono Bocina ===");
Console.WriteLine("Abre en tu teléfono una de estas direcciones (mismo Wi-Fi que la PC):");
foreach (var ip in LanIps()) Console.WriteLine($"  http://{ip}:{port}");
Console.WriteLine($"  http://localhost:{port}  (solo para probar en esta PC)");
Console.WriteLine();
Console.WriteLine("Si Windows pregunta por el firewall, pulsa Permitir: si no, el teléfono no podrá conectarse.");
Console.WriteLine("Pulsa Ctrl+C para salir.");
Console.WriteLine();

app.Run();
capture?.StopRecording();
capture?.Dispose();

static IEnumerable<string> LanIps() =>
    NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
        .Select(a => a.Address.ToString())
        .Distinct();

// Un WebSocket no admite dos envíos a la vez: cada cliente tiene su candado
// para que el envío de audio y el cierre limpio no se pisen.
sealed class ClientConn
{
    public required WebSocket Ws { get; init; }
    public SemaphoreSlim SendLock { get; } = new(1, 1);
    // Se marca en cuanto el cliente pide cerrar: así el envío de audio
    // deja de mandarle cuadros mientras se hace el cierre limpio.
    public volatile bool Closing;
}

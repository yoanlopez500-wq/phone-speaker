public static class PlayerHtml
{
    public const string Page = """
<!DOCTYPE html>
<html lang="es">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no">
<title>Teléfono Bocina</title>
<style>
  * { box-sizing: border-box; }
  body { margin: 0; font-family: system-ui, -apple-system, sans-serif; background: #101418; color: #eef2f5; min-height: 100vh; display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 24px; text-align: center; }
  h1 { font-size: 26px; margin: 0 0 4px; }
  p.sub { color: #9fb0bd; margin: 0 0 28px; font-size: 15px; }
  #btn { width: 160px; height: 160px; border-radius: 50%; border: 0; background: #0b5fa5; color: #fff; font-size: 64px; cursor: pointer; box-shadow: 0 8px 30px rgba(11,95,165,.5); }
  #btn.playing { background: #c0392b; box-shadow: 0 8px 30px rgba(192,57,43,.5); }
  #status { margin-top: 24px; font-size: 18px; font-weight: 600; min-height: 26px; }
  #stats { margin-top: 8px; font-size: 13px; color: #9fb0bd; min-height: 18px; }
  .row { margin-top: 26px; width: 100%; max-width: 320px; text-align: left; }
  .row label { display: block; font-size: 14px; color: #9fb0bd; margin-bottom: 6px; }
  .row input[type=range] { width: 100%; accent-color: #0b5fa5; }
  .row select { width: 100%; padding: 12px; font-size: 16px; border-radius: 10px; border: 1px solid #33404d; background: #1a2129; color: #eef2f5; }
  footer { margin-top: 36px; font-size: 12px; color: #6b7c8a; }
</style>
</head>
<body>
<h1>📱🔊 Teléfono Bocina</h1>
<p class="sub">El audio de tu PC, en tu teléfono. Sin anuncios, sin cuentas.</p>
<button id="btn">▶</button>
<div id="status">Toca ▶ para escuchar</div>
<div id="stats"></div>
<div class="row">
  <label for="vol">Volumen</label>
  <input type="range" id="vol" min="0" max="100" value="80">
</div>
<div class="row">
  <label for="buf">Retraso (búfer) — si se corta el audio, súbelo</label>
  <select id="buf">
    <option value="80">Bajo (~80 ms, puede cortarse)</option>
    <option value="160" selected>Normal (~160 ms)</option>
    <option value="320">Alto (~320 ms, más estable)</option>
  </select>
</div>
<footer>Teléfono Bocina · audio en vivo desde tu PC por Wi-Fi</footer>
<script>
const workletCode = `
class BocinaWorklet extends AudioWorkletProcessor {
  constructor() {
    super();
    this.queue = [];
    this.readPos = 0;
    this.priming = true;
    this.targetSamples = 160 * 48;
    this.underruns = 0;
    this.received = 0;
    this.calls = 0;
    this.port.onmessage = (e) => {
      const d = e.data;
      if (d.targetMs !== undefined) this.targetSamples = d.targetMs * 48;
      else if (d.clear) { this.queue = []; this.readPos = 0; this.priming = true; }
      else if (d.chunk) { this.queue.push(d.chunk); this.received++; }
    };
  }
  bufferedSamples() {
    let n = 0;
    for (let i = 0; i < this.queue.length; i++) n += this.queue[i].length;
    return n / 2 - this.readPos / 2;
  }
  process(inputs, outputs) {
    const outL = outputs[0][0];
    const outR = outputs[0][1];
    const n = outL.length;
    if (this.priming) {
      if (this.bufferedSamples() >= this.targetSamples) this.priming = false;
      else { outL.fill(0); outR.fill(0); }
    }
    if (!this.priming) {
      let need = n * 2;
      let written = 0;
      while (need > 0 && this.queue.length > 0) {
        const chunk = this.queue[0];
        const avail = chunk.length - this.readPos;
        const take = Math.min(avail, need);
        for (let i = 0; i < take; i += 2) {
          outL[written / 2] = chunk[this.readPos + i];
          outR[written / 2] = chunk[this.readPos + i + 1];
          written += 2;
        }
        this.readPos += take;
        need -= take;
        if (this.readPos >= chunk.length) { this.queue.shift(); this.readPos = 0; }
      }
      if (need > 0) {
        for (let i = written / 2; i < n; i++) { outL[i] = 0; outR[i] = 0; }
        this.underruns++;
      }
    }
    if (++this.calls >= 240) {
      this.calls = 0;
      this.port.postMessage({ bufferedMs: Math.round(this.bufferedSamples() / 48), underruns: this.underruns, received: this.received });
    }
    return true;
  }
}
registerProcessor('bocina-worklet', BocinaWorklet);
`;

const $ = id => document.getElementById(id);
let ctx = null, worklet = null, gain = null, ws = null, wakeLock = null;
let playing = false, chunks = 0;

function setStatus(t) { $('status').textContent = t; }

async function initAudio(rate) {
  ctx = new AudioContext({ sampleRate: rate, latencyHint: 'interactive' });
  await ctx.resume();
  const blob = new Blob([workletCode], { type: 'application/javascript' });
  await ctx.audioWorklet.addModule(URL.createObjectURL(blob));
  worklet = new AudioWorkletNode(ctx, 'bocina-worklet', { outputChannelCount: [2] });
  gain = ctx.createGain();
  gain.gain.value = parseFloat($('vol').value) / 100;
  worklet.connect(gain).connect(ctx.destination);
  worklet.port.onmessage = (e) => {
    const s = e.data;
    $('stats').textContent = 'Recibidos: ' + chunks + ' paquetes · Búfer: ' + s.bufferedMs + ' ms · Cortes: ' + s.underruns;
  };
  worklet.port.postMessage({ targetMs: parseInt($('buf').value) });
  try { wakeLock = await navigator.wakeLock.request('screen'); } catch (e) { /* sin WakeLock, no pasa nada */ }
}

async function start() {
  if (playing) return;
  playing = true;
  $('btn').textContent = '⏸';
  $('btn').classList.add('playing');
  setStatus('Conectando…');
  const proto = location.protocol === 'https:' ? 'wss' : 'ws';
  ws = new WebSocket(proto + '://' + location.host + '/ws');
  ws.binaryType = 'arraybuffer';
  ws.onmessage = async (ev) => {
    if (typeof ev.data === 'string') {
      const format = JSON.parse(ev.data);
      try {
        await initAudio(format.sampleRate);
        setStatus('Sonando 🔊');
      } catch (err) {
        setStatus('Tu navegador no permite el audio. Prueba con Chrome.');
        stop();
      }
      return;
    }
    if (!worklet) return;
    const pcm = new Int16Array(ev.data);
    const f = new Float32Array(pcm.length);
    for (let i = 0; i < pcm.length; i++) f[i] = pcm[i] / 32768;
    worklet.port.postMessage({ chunk: f });
    chunks++;
  };
  ws.onclose = () => { if (playing) { setStatus('Se cortó la conexión. Toca ▶ para reconectar.'); stop(); } };
  ws.onerror = () => { if (playing) { setStatus('No se pudo conectar. Revisa que estés en el mismo Wi-Fi que la PC.'); stop(); } };
}

function stop() {
  playing = false;
  $('btn').textContent = '▶';
  $('btn').classList.remove('playing');
  if (ws) { try { ws.close(); } catch (e) {} ws = null; }
  if (ctx) { ctx.close().catch(() => {}); ctx = null; worklet = null; gain = null; }
  if (wakeLock) { wakeLock.release().catch(() => {}); wakeLock = null; }
}

$('btn').addEventListener('click', () => { playing ? stop() : start(); });
$('vol').addEventListener('input', () => { if (gain) gain.gain.value = parseFloat($('vol').value) / 100; });
$('buf').addEventListener('change', () => {
  if (worklet) {
    worklet.port.postMessage({ targetMs: parseInt($('buf').value) });
    worklet.port.postMessage({ clear: true });
  }
});
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'visible' && playing && wakeLock === null) {
    navigator.wakeLock.request('screen').then(w => { wakeLock = w; }).catch(() => {});
  }
});

// Para pruebas automáticas: ?autoplay=1 arranca solo.
if (new URLSearchParams(location.search).has('autoplay')) start();
</script>
</body>
</html>
""";
}

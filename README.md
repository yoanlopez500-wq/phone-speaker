# 📱🔊 Teléfono Bocina

Convierte tu teléfono en una **bocina inalámbrica de tu PC**. Ves una película en tu monitor y el audio sale del teléfono. **Gratis, sin anuncios, sin cuentas, sin límite de tiempo.**

## Cómo se usa (sin saber de programación)

1. Descarga **`PhoneSpeaker.exe`** de este repo (está en la lista de archivos, arriba; también en [Releases](https://github.com/yoanlopez500-wq/phone-speaker/releases/tag/v1.0.0)).
2. Haz doble clic en el archivo en tu PC (Windows 10 u 11).
3. Si Windows pregunta por el firewall, pulsa **Permitir**: si no, el teléfono no podrá conectarse.
4. En la ventana negra verás direcciones como `http://192.168.1.5:8080`. Abre una de esas en el navegador de tu teléfono (Chrome). **La PC y el teléfono tienen que estar en el mismo Wi-Fi.**
5. Toca **▶** en la página. Eso es todo.

## Consejos

- **Si el audio se corta:** en la página, sube el retraso (búfer) a Alto.
- **Si el audio va atrasado con el video:** baja el búfer a Bajo.
- Sube el volumen en el teléfono. También puedes conectar audífonos al teléfono.
- Deja la página abierta mientras ves la película: si se apaga la pantalla, se corta el audio (la página intenta mantenerla encendida sola).
- Para parar, toca ⏸ en la página o cierra la ventana negra en la PC.

## Cómo funciona

Un programita en la PC agarra el audio que está sonando (captura loopback de Windows) y lo transmite por Wi-Fi al navegador del teléfono, que lo reproduce. No se instala nada en el teléfono: solo se abre una página web. No se envía nada a ningún servidor de internet, todo queda en tu red local.

## Para desarrolladores

```bash
dotnet run --project src/PhoneSpeaker.csproj   # corre el servidor en Linux/Windows
dotnet run -- --test-tone                     # emite un tono de prueba (para probar sin audio)
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true  # genera el .exe
```

- `src/Program.cs` — servidor: captura WASAPI loopback (NAudio), transmite PCM 16-bit 48 kHz por WebSocket.
- `src/PlayerHtml.cs` — la página del teléfono: AudioWorklet con búfer anti-cortes, control de volumen y WakeLock.
- Opciones: `--port 8080` (cambiar el puerto), `--test-tone` (tono de prueba).

## Nota

Proyecto escrito desde cero. No está afiliado a AudioRelay ni a ninguna otra app parecida. Usa [NAudio](https://github.com/naudio/NAudio) (licencia MIT) y ASP.NET Core.

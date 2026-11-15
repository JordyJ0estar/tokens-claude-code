# Tokens Claude Code — en C#

Prueba de rendimiento: el mismo widget que [`claude-tokens-widget`](../claude-tokens-widget), reescrito en **C# compilado** con .NET Framework 4.8, que ya viene con Windows. Un solo `TokensWidget.exe` de unos 80 KB, sin Node.js ni PowerShell. Resultados en [RENDIMIENTO.md](RENDIMIENTO.md).

Es un proyecto aparte: no comparte código con el widget principal ni lo modifica, y pueden estar abiertos los dos a la vez.

## Instalar

Doble clic en **`instalar.cmd`**. No pide administrador ni descarga nada:

1. Compila `TokensWidget.exe` con el `csc` que trae Windows.
2. Lo copia a `%LOCALAPPDATA%\TokensClaudeCodeCsharp`.
3. Crea «Tokens Claude Code» en el menú Inicio y, si aceptas, en el escritorio.
4. Pregunta si debe abrirse al iniciar sesión. Si aceptas, también lo deja aprobado en Configuración › Aplicaciones › Inicio; sin esa aprobación Windows omite la entrada.

Para compartirlo, envía la carpeta del repo (o un zip) y que la otra persona ejecute `instalar.cmd`. Para quitarlo: «Desinstalar Tokens Claude Code» en el menú Inicio.

## Compilar y abrir sin instalar

```bash
build.cmd
```

```bash
TokensWidget.exe
```

`build.cmd` usa el `csc.exe` que trae Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319`); no hay que instalar nada.

## Qué incluye

| Archivo | Rol |
|---|---|
| `TokensWidget.cs` | Lectura incremental de transcripts, límites del plan, widget dibujado a mano (Moderno y Clásico), bandeja, instancia única |
| `Ajustes.cs` | Ventana de Ajustes con el mismo diseño que la del widget principal: oscura, barra lateral con búsqueda, interruptores, segmentados, rueda de color con barra de brillo, hex y RGB, favoritos |
| `Config.cs` | Ajustes, permisos, temas e inicio con Windows |
| `instalar.cmd` / `instalar.ps1` | Instalador y desinstalador para el usuario actual |

Funciones:
- **Permisos propios:** la primera vez pide los mismos tres permisos que el widget principal (uso, cuenta, plan).
- **Ajustes guardados:** estilo, tema, colores, fuente, transparencia, fijar, minimizar, oculto y favoritos. La primera vez copia la apariencia del widget principal como punto de partida; después son independientes.
- **Cabecera:** fijar, minimizar, ocultar en la bandeja (si está fijado pregunta antes de soltarlo) y la rueda de Ajustes.
- **Abrirlo de nuevo** lo trae al frente. **Abrir al iniciar sesión** usa `HKCU\...\Run` con `--startup`, que respeta si lo dejaste oculto, y lo aprueba en Aplicaciones de inicio de Windows. El interruptor solo aparece activo si Windows de verdad lo va a abrir; si lo desactivas en Configuración, se ve apagado.
- **Revocar** borra permisos y cachés del clon.

## Cómo cuenta (validado el 2026-10-29)

- **Una respuesta, una vez:** cada respuesta del modelo se escribe varias veces en el log mientras se genera. Se cuenta una sola vez, con la copia que trae más output, porque la primera puede venir a medias. Contra un cálculo independiente en node, los 34 días y semanas cerrados dan idénticos en input, output y escritura y lectura de caché.
- **Contexto de la sesión:** es lo que se reenvía en cada respuesta (input más caché de la última). Coincide con el indicador de contexto de la app. El **Total** de la sesión es mucho mayor porque suma ese contexto en cada respuesta.
- **Límites del plan:** coinciden con el panel de la app (5 h y semanal, mismo % y mismos reinicios). La API tiene límite de consultas (429), así que:
  - el uso se consulta cada 3 minutos y el perfil una vez al día;
  - ante un 429 espera lo que pide la API, o duplica la espera hasta 30 minutos;
  - mientras tanto muestra el último dato con su antigüedad.

Para validar:

```bash
TokensWidget.exe --dump totales.txt
```

Escribe los totales crudos por día y por semana y el contexto de la sesión, para compararlos con otra fuente.

## Dónde guarda

`%APPDATA%\claude-tokens-widget-csharp\`:

| Archivo | Contenido |
|---|---|
| `consent.json` | Permisos |
| `settings.json` | Apariencia y ventana |
| `plan-cache.json` | % del plan, sin el token |
| `usage-cache-csharp.bin` | Contadores ya leídos de cada transcript |

Respeta la variable `APPDATA`, igual que `tokens.js`, así que se puede probar con una carpeta aislada.

## Límites

- No tiene versión macOS.
- No se probaron con clics reales: los diálogos de permisos, el selector de fuentes ni el arrastre de la rueda.

## Medir

```bash
TokensWidget.exe --bench resultado.txt
```

Mide el primer dibujo, 5 actualizaciones, cambiar color y estilo, abrir y sincronizar Ajustes y la memoria en reposo. Deja capturas del widget, del estilo Clásico y de cada página de Ajustes (`resultado.txt*.png`).

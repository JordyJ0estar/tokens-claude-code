# Auditoría de rendimiento: PowerShell + node vs C# compilado

## Comparación directa (versiones actuales, 2026-10-29)

Widget principal en `eb5a709` contra el clon en `8d4e1a6`, con las mismas condiciones para los dos:
- `%APPDATA%` aislado y sin permiso de plan (sin red).
- 1 corrida en frío y 5 en caliente, alternadas; la tabla da la mediana.
- Las mismas métricas en ambos (copia del widget de PowerShell con un cuerpo de medición y `TokensWidget.exe --bench`).

| Métrica (mediana de 5) | PowerShell + node | C# | C# es |
|---|---|---|---|
| Abrir hasta ver datos (caché caliente) | 2 056 ms | 253 ms | 8× más rápido |
| Abrir sin caché (lee ~270 MB) | 3 825 ms | 2 105 ms | 1,8× |
| Actualización de cada minuto | 184 ms | 19 ms | 10× |
| Cambiar un color | 10,1 ms | 3,1 ms | 3× |
| Cambiar de estilo (recrea el diseño) | 188 ms | 6,7 ms | 28× |
| Abrir Ajustes | 592 ms | 113 ms | 5× |
| Sincronizar Ajustes | 0,66 ms | 0,02 ms | 33× |
| Memoria privada | 95,9 MB | 35,6 MB | 2,7× menos |
| Working set | 137,9 MB | 59,6 MB | 2,3× menos |

Tiempos de arranque de cada corrida, sin outliers:

| Versión | Corridas (ms) |
|---|---|
| PowerShell | 1 988, 2 165, 2 047, 2 056, 2 101 |
| C# | 259, 255, 243, 248, 253 |

**Uso real.** Los dos widgets del usuario abiertos a la vez durante 2 minutos, con permiso de plan y actualizando cada minuto:

| | PowerShell + node | C# |
|---|---|---|
| CPU del proceso | 328 ms | 109 ms |
| Procesos node lanzados | 2, ~172 ms de CPU cada uno | 0 |
| CPU total en 2 min | ~670 ms (~0,56 % de un núcleo) | 109 ms (~0,09 % de un núcleo) |
| Memoria privada | 91,7 MB | 41,5 MB |

**Lo que hace falta instalar:** el widget de PowerShell necesita Node.js; el clon es un `.exe` de ~80 KB que usa .NET Framework 4.8, ya incluido en Windows.

**Conclusión:** en reposo los dos son livianos (menos de 1 % de un núcleo). La diferencia está en abrirlo, en cada actualización y en la memoria. Ahí el clon es entre 3 y 30 veces más rápido y usa menos de la mitad de memoria, porque no carga PowerShell ni lanza node cada minuto. El único punto donde se acercan es la primera lectura sin caché: en esa fase manda el análisis del JSON, y node lo hace más rápido que `JavaScriptSerializer`.

Medido el 2026-10-29 en el mismo equipo (Windows 11, .NET Framework 4.8, ~270 MB de transcripts de Claude Code, 102 archivos). Mismos datos, permisos y ajustes; caché del plan reciente en ambos (sin red durante la medición).

## Resultados

| Métrica | Widget actual (PowerShell + node) | Clon (C# compilado) | Diferencia |
|---|---|---|---|
| Arranque hasta el primer dibujo con datos (caché caliente) | 2 092 ms | 725 ms | 2,9× más rápido |
| Actualización de cada minuto | 160–200 ms (proceso node aparte) | 16–22 ms (en el mismo proceso) | ~9× más rápido |
| Redibujar la ventana | 2,2 ms | 1,4 ms | similar |
| Memoria privada en reposo | 83–91 MB | 33 MB | 2,7× menos |
| CPU en reposo (60 s) | 156 ms (0,02 %) + node 1 vez/min (~100 ms de CPU) | 109 ms (0,02 %), incluye su actualización | similar |
| Primera lectura sin caché (270 MB) | ~1,5 s (node) | ~2,4 s (JavaScriptSerializer) | node más rápido, solo la primera vez |
| Tamaño en disco | `widget-windows.ps1` + `ajustes-windows.ps1` + `tokens.js` + Node.js instalado | `TokensWidget.exe` de 33 KB | sin dependencias |
| Caché de uso | 2 MB (JSON) | 0,8 MB (binaria) | |

Los números de ambos coinciden: mismos promedios (13,4M sesión, 43,9M día, 181,4M semana) y mismos % del plan.

## Clon completo (con Ajustes, permisos y estilo Clásico)

Medido después de completar el clon. Se usó una carpeta `%APPDATA%` aislada y caché caliente.

| Métrica | Widget actual (PowerShell) | Clon C# completo |
|---|---|---|
| Arranque hasta el primer dibujo | 2,1 s | 0,3–0,55 s |
| Abrir Ajustes | ~0,4 s (1.ª vez) / ~0,16 s | 0,13 s |
| Sincronizar Ajustes | ~1,3 ms | 0,02–0,09 ms |
| Cambiar un color | ~18 ms | 4–5 ms |
| Cambiar de estilo (recrea el diseño) | ~150–300 ms | 7–10 ms |
| Actualización por minuto | 160–200 ms (node) | 20–25 ms |
| Memoria privada | 83–91 MB | 36 MB |

Completar el clon con la ventana de Ajustes no cambió su consumo de forma notable: subió de 33 a 36 MB y el `.exe` pasó de 33 a unos 80 KB.

## De dónde sale el costo del widget actual

1. **Arranque (~2,1 s):** iniciar PowerShell (~0,5–0,8 s), compilar las funciones nativas con `Add-Type` (~0,4–0,7 s), una llamada a node para los datos y crear los controles.
2. **Cada minuto:** lanzar node (~110 ms de reloj, 60–140 ms de CPU) y leer su JSON. La interfaz no se congela porque corre aparte, pero es el costo dominante.
3. **Memoria:** el runtime de PowerShell ocupa por sí solo la mayor parte de los ~85 MB.

Lo que ya se optimizó en el widget actual: lectura incremental de transcripts, actualización en segundo plano, controles creados una vez y actualizados en el lugar, ajustes sin node.

## Mejoras posibles sin cambiar de lenguaje

| Mejora | Ahorro esperado |
|---|---|
| Guardar compilado el ensamblado de `Add-Type` (DLL en `%APPDATA%`) y cargarlo en vez de recompilar | ~0,4–0,7 s al abrir |
| No actualizar mientras está oculto en la bandeja | el costo de node por minuto mientras está oculto |
| Subir el intervalo a 2 minutos (el plan ya se consulta como mucho cada 2 min) | la mitad de los lanzamientos de node |

## Conclusión

El clon en C# es ~3× más rápido al abrir, ~9× más rápido al actualizar y usa ~2,7× menos memoria. Además **elimina el requisito de instalar Node.js** para quien lo descargue, que es la mayor fricción del widget actual. El CPU en reposo es despreciable en ambos.

Desde el 2026-10-29 el clon tiene Ajustes, permisos propios, estilo Clásico y guarda sus ajustes. Para estar a la par del widget actual le falta un instalador y la versión macOS.

## Cómo se midió

- **C#:** `TokensWidget.exe --bench archivo.txt` mide el primer dibujo desde el inicio del proceso, 5 actualizaciones, 20 redibujos y la memoria tras 3 s en reposo.
- **PowerShell:** una copia aislada del widget con la misma secuencia: instancia propia, `%APPDATA%` temporal con las cachés copiadas y el plan marcado como reciente.
- **Reposo:** CPU y memoria de ambos procesos corriendo normal durante 60 s.

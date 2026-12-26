# KotH fase 5, paso 2: AssetBundle de UI

## Resumen

| Dato | Valor |
| :--- | :--- |
| Revisión del catálogo Android | 46 -> **47** (47 añadida a `fromRevisions`) |
| Bundle (nombre interno y en Octo) | `ui/koth/koth_ui.unity3d` |
| Archivo | `content/resources/ui-koth/4177674D515942_5199e48f29c6f9392e03d4a7f21a2e94.bundle` |
| Tamaño | 117 951 bytes (md5 = sufijo del nombre) |
| Entrada del manifiesto | `koth-ui-sprites`, octoId 5399, objectName `wgMQYB` (`/cdn/wgMQYB`), etiqueta `common` |
| Container keys | `assets/colorful/assetbundleresources/ui/koth/<nombre>.png` |
| CAB | `CAB-` + md5 de `kickflight generated ui/koth/koth_ui.unity3d` |

## Sprites

Cada uno es un Sprite más su Texture2D RGBA32 (sin pérdida), 1 mip, pivot (0.5, 0.5),
100 px por unidad, border 0, quad completo.

| Nombre | Tamaño (px) |
| :--- | :--- |
| `koth_bar_frame` | 1080x168 |
| `koth_bar_fill` | 1032x120 |
| `koth_bar_edge` | 128x160 |
| `koth_bar_contested` | 1032x120 |
| `koth_banner` | 1024x256 |
| `koth_icon_zone` | 256x256 |
| `koth_icon_zone_bold` (icono de zona preferido) | 256x256 |
| `koth_icon_contested` | 256x256 |
| `koth_icon_slow` | 128x128 |

Los PNG fuente están en `assets/generated/koth-ui/`.

## Plantilla

Bundle Android original de un solo sprite, `ui/kicker/thumbnail_pc_001_001.unity3d`
(`Kick-Flight-Assets/octo_sorted/3_unity_bundles/41425373765375_aed8b0ebda9b0935a3521d8847b57adb.bundle`):
Unity 2018.4.11f1, BuildTarget 13 (Android), sin referencias externas.

## Reconstruir y ampliar

1. Copiar `<nombre>.png` (RGBA) a `assets/generated/koth-ui/`.
2. Añadir `<nombre>` a la lista `ASSETS` de `scripts/build-koth-ui-bundle.py`.
3. Ejecutar (requiere UnityPy 1.25.3 y el hermano `Kick-Flight-Assets`):

       .local/assets-venv/bin/python scripts/build-koth-ui-bundle.py --regenerate-catalog

`--dry-run` solo construye y verifica. La salida es determinista. Si cambia el bundle,
el script sube la revisión; si no cambia, no modifica nada.

Cuidado con el constructor del catálogo:

- `--regenerate-catalog` usa una copia del manifiesto y la URL de los fixtures actuales.
  Ejecutar `build-title-resource-catalog.py` sin argumentos repunta los siete logos Fenix a
  `.local` y cambia el host según `config/server-host.json`.
- Esa vía necesita que `.local/localize-bundles` y `.local/weapon-costume-fallbacks` existan.
  En un checkout nuevo, ejecutar antes el constructor sin argumentos y descartar sus cambios
  en `config/` y `content/`.
- Los ids de alias se numeran desde el máximo id primario + 1. Por eso la entrada usa un id
  libre por debajo del máximo (5399): un id mayor renumeraría las 178 filas de alias.

## Efecto en clientes actuales

- En el arranque del título, el cliente descarga los bundles con etiqueta `common` o `title`
  (`DownloadTypeExtensions.GetDownloadTags`, RVA `0x149CA60`). Los clientes Android actuales
  **sí descargarán** este bundle (115 KiB). Ningún código actual lo referencia.
- El diff del catálogo es aditivo: ninguna fila existente cambia de contenido, orden ni id.
- Sin probar en dispositivo o emulador.

## Pendiente para 1C

`LoadManager.LoadSprite` (RVA `0x16E22A4`) parece resolver un bundle por sprite. No está
confirmado qué nombre de asset pide, así que no se debe asumir que
`LoadSprite("ui/koth/koth_bar_frame")` funcione. 1C debe cargar el bundle
`ui/koth/koth_ui.unity3d` y pedir cada `Sprite` por nombre, o comprobar antes ese mapeo.

## HUD de batalla, etapa 1 (libkfpatch, `hooks_kothhud.c`)

Sustituye la prueba de un solo icono. Sin hooks ni caves nuevos: usa `TimeView.SetTime` (slot 26),
`GameManager.UpdateState` (slot 29) y `CreateGoalObject` (slot 28).

- Los nueve sprites salen del bundle embebido. La prueba del bundle servido (`KF_KOTHHUD_SERVED`) y el
  respaldo por archivo se han quitado.
- Objetos colgados de `Canvas` (750x1334), justo después de `Panel` y antes de `GameStart`, anclados arriba
  al centro. Se crean en cada partida y los handles se liberan al empezar la siguiente.
- Entradas: `kf_koth_view` (`ms`, no `shown_ms`), estado de zona CAPTURING/CONTESTED/COMPLETE a
  `owner_inside`/`enemy_inside`/`captured`, equipo local de `BattleInfo.MyPlayerBattleInfo+0x58`
  (con comprobación de nulos). Al terminar la partida se usa `kf_koth_final_view`, porque
  `kf_koth_view` deja de responder y la barra no llegaría a mostrar 100 %.
- Todas las decisiones son de `koth_hud_logic`; los widgets solo se tocan con sus bits sucios.
- Relleno inclinado: `UI.Mask` sobre el sprite de relleno y el relleno se desliza `(1-p)*(172-inclinación)`.
  El stencil funciona en el dispositivo.
- Banderas en KotH: se desactivan `FlagBattleTeamScoreView._scoreRoot` (+0x38: marcador superior y línea
  de distancia; el temporizador no depende de él) y los `MiniMapFlagCircleIconView`. Las vistas siguen
  vivas. Los marcadores "G" del minimapa se mantienen.
- Flags de compilación: `KF_KOTHHUD_OFF=1` (sin HUD), `KF_KOTHHUD_DEMO=1` (entradas sintéticas para
  capturas; nunca en una versión publicable).

### Diferencias respecto a la maqueta

- Disposición medida en capturas release a 720x1280 (16:9; píxeles de la captura, aproximados a ±2): barra
  izquierda x 143..314, barra derecha x 408..579, ambas y 94..121; temporizador x 322..399, y 142..173 (la caja de
  prórroga ocupa casi lo mismo, x 321..401). Las barras no tapan el temporizador: quedan unos 21 px por debajo de
  ellas hasta él y, en horizontal, unos 8 px libres a cada lado. Verificado en pantalla por el usuario el
  2026-12-25. La maqueta coloca las piezas de otra forma respecto al temporizador; no se han movido.
- Inactiva: color de equipo atenuado (la maqueta usa gris).
- El icono de disputa (36x36) va en el extremo exterior de cada barra.
- "Completa": el destello de borde recorre la barra.

### Proporciones de pantalla

Comprobadas 16:9, 19.5:9 y 4:3 (`wm size` con redimensionado forzado). Antes de ocultar las banderas, las
barras quedaban dentro del marcador de puntuación y sin tocar la línea de distancia; en 16:9 había unas
25 unidades entre la barra y el temporizador.

### Verificación en emulador (2026-12-25, `KickFlight_VPSTest -read-only`, servidor local)

- Sintética (`KF_KOTHHUD_DEMO=1`, antes de ocultar banderas): los cuatro estados, ambos equipos locales,
  0/1/50/99/100 %. Capturas `demo916-*`.
- APK sin demo: dos KotH seguidas y después una Flag Flight en el mismo proceso, sin cierres; en KotH sin
  marcador, línea de distancia ni círculos; en Flag Flight el HUD de siempre. Capturas `rel-*`.
- **No probado en la etapa 1** (resuelto en la etapa 2): una captura real de zona reflejada en las barras. En las partidas observadas las barras se
  quedaron en 0 %; la ruta `kf_koth_view` -> barras solo se ha visto en reposo, y
  `kf_koth_final_view` no se ha visto en pantalla. Se intentó con el centro de zona movido
  (`KF_KOTH_DIAG`), pero el mapa cambia en cada partida.

### Restos de bandera todavía visibles en KotH (estado al cerrar la etapa 1)

- Bajo el efecto de confusión de un Kicker enemigo aparecen banderas junto a los retratos, sobre el
  indicador de compañero y en el minimapa, con líneas a la meta (`rel-koth2-10.png`).
- Los marcadores "G" del minimapa (se mantienen a propósito).

### Sin resolver (estado al cerrar la etapa 1)

- En un segundo arranque de la app en el emulador local, el cliente vuelve a pedir
  `timeline/gameready/gr_00702_03.unity3d` (36,92 KB) y muestra "Communication Error". La entrada del
  catálogo no la cambia esta rama; causa desconocida.
- Las dos pruebas `IosResourceCatalogTests` fallan en esta máquina porque falta
  `.local/Fenix-2.11.807.apk`.

## HUD de batalla, etapa 2 (captura real, anuncios, prórroga, lentitud, restos de bandera)

Sin hooks, slots ni caves nuevos y **0 veneers usados** (las dos libres siguen libres). Todo cuelga de los hooks de la etapa 1.

### Captura real
Flag de prueba `KF_KOTH_CENTRE_ON_ME=1` (exige `KF_KOTH_DIAG=1`, apagado por defecto, nunca en una versión publicable): tras el
inicio, la zona que llena el equipo local pasa a la posición del jugador local. Solo cambia el centro; reglas, tiempos, decisión y
publicación son los de siempre. El centro no viaja por la sala, así que sirve para partidas locales con un único cliente humano.
Observado: capturando, porcentaje creciente, disputada (bots), completa y vista final al 100 %. El porcentaje mostrado coincide con
`floor(ms*100/capture_ms)` (99 % como tope hasta completar) sobre los mismos `ms` que usa la decisión. No se cambiaron las reglas.

### Anuncios
`koth_banner` propio (440x110) bajo `Canvas`, centrado, `y` = 520 unidades; en prórroga `y` = 640, porque el aviso nativo de
prórroga ocupa la franja de 520. Textos servidos `koth.contested`, `koth.overtime`, `koth.captured` con respaldo en inglés. Duración
y repetición las decide `koth_hud_logic` (2 s; prioridad capturada > prórroga > disputada). Sin raycast (tampoco las etiquetas).

### Prórroga
En el hook de `TimeView.SetTime` se escribe `OVERTIME m:ss` en `_extensionText` (+0x48) una vez por segundo. **Es un
`Colorful.LocalizeText` (subclase de `UnityEngine.UI.Text`), no TextMeshPro**: escribirlo con `TMP_Text.set_text` cerraba el juego
al empezar la prórroga (SIGSEGV en UnityMain). Se usa `UI.Text.set_text` (0x266BC94) solo si la clase hereda de `UI.Text`; si no,
se reactivan los dígitos (`_seconds`, +0x38). `TimeView` es por partida; además se repone `common.suddenDeath` al reiniciar.

### Icono de lentitud
`koth_icon_slow` (32x32) a la derecha del icono de zona mientras el jugador local, vivo, está en una zona que frena. Se oculta si
el icono nativo está encendido: `_conditionParameterWithoutAbility.SpeedRate` (controlador +0x18, +0x18) < 1, que es el criterio de
`MemberIconView`. La lentitud de zona escribe el otro agregado (+0x10), así que no cuenta, y un aumento neto de velocidad no lo
oculta. Límite: un aumento y una lentitud simultáneos se ven como su producto.

### Restos de bandera ocultos (solo KotH)
Búsqueda por el `Canvas` una vez por segundo (también durante la introducción, desde `GameManager.UpdateState`) hasta que el número
se estabiliza; después se reaplica una vez por segundo. Se desactivan, con vistas y presentadores vivos:
`FlagBattleTeamScoreView._scoreRoot` (+0x38), `MiniMapGoalIconView` (las "G"), `MiniMapFlagCircleIconView`,
`MiniMapFlagIconView` (banderas y líneas), la imagen `MemberIconView` +0x78 (bandera del retrato, asignación inferida de
`SetFlagSprite`) y `PlayerLookIcon(Clone)/Icon/Flag` (indicador de jugador fuera de pantalla). 27 objetos en una partida 4 contra 4.
`_scoreRoot` sigue con `activeSelf=0` cuando se decide el ganador (puntuación interna 0 -> 1).

### Restos todavía visibles
- Pantalla de transición a resultados: banner "3 2 1 | 1 2 3" con línea de meta y "G" (inferido
  `Colorful.ResultFlagFlightScoreView`, del flujo de resultados, no del HUD de batalla). No se tocó.
- Contadores con iconos de bandera en la tabla de resultados.
- El efecto de disfraz/confusión no volvió a aparecer tras el cambio: los objetos que mostraba quedan desactivados por nombre o
  clase, pero no está visto en pantalla bajo ese efecto.

### Diferencias respecto a la maqueta (añadidas)
- El anuncio va más abajo (520 / 640) que la franja 400-480 propuesta.
- La prórroga se muestra en la caja amarilla nativa de "Sudden Death", no en un elemento propio.
- El aviso nativo de prórroga del juego se mantiene junto al nuestro.

### Verificación release de la etapa 2 (incompleta)
APK `Fenix-koth5-release.apk` (cf8ec74, sin flags de diagnóstico). Proceso 1: tres KotH seguidas; SIGABRT en UnityMain unos 3,5 s
después del final de la tercera (SIGSEGV del guest en `libunity.so+0x2b9f24`, precedido por "unity release guard: rejected old
block", fallo ya anotado en `koth.md` 15.3). Proceso 2: KotH, Flag Flight (HUD y marcador intactos) y KotH sin fallos; la
siguiente se interrumpió. **No se repitió con el HUD apagado** (`Fenix-koth5-hudoff.apk` quedó compilado, sin probar), así que el
fallo no está atribuido ni descartado.

#### Análisis estático del cierre
- `libunity+0x2b9f24` es el `bl 0x2ba824` de la función que empieza en `0x2b9edc`; `0x2ba824` es el release de bloques con contador
  que protege `hooks_unity.c`. El fallo ocurre en un `memset` llamado desde ese camino; no hay símbolos y no se sabe qué función
  hace el `memset`, sobre qué objeto, ni qué corrompe `elem+0x200`.
- El guard solo pone a 0 un slot con valor inválido y llama al original (fuga, no doble liberación). No explica el `memset`; no se
  puede afirmar que lo cause ni descartarlo.
- Misma clase que la "Family 5" de `exception-review-2.11.800.md` y que los cierres de `koth.md` 15.3 (anteriores al HUD), pero
  con offsets y valores distintos: **no es una coincidencia exacta**.
- Revisión de la limpieza de `hooks_kothhud.c`: sin doble liberación de handles ni llamadas sobre objetos destruidos (todo pasa
  por `alive()`). Detalles menores, sin relación demostrada con el cierre: el texto de prórroga solo se repone al reiniciar (y se
  repone la cadena `common.suddenDeath`, no una copia del original) y los sprites se vuelven a cargar en cada partida (no medido
  si se acumulan).
- **Veredicto: sin atribuir.** Falta repetir la serie con `KF_KOTHHUD_OFF=1`: al menos dos procesos de 4 o más KotH seguidas con
  el HUD y otros dos sin él, comparando cierres y líneas "rejected old block".

### Banner de transición a resultados
Se dibuja después de FINISH, en el flujo de resultados (`ResultAnnounceDisplay.Initialize`, 0x18852B8; vista inferida
`ResultFlagFlightScoreView`), así que **no es HUD de batalla** y queda fuera del alcance. Para ocultarlo sin hooks nuevos se
podría desactivar el objeto de esa vista desde `GameManager.UpdateState` cuando la partida KotH entre en el estado de resultados,
con la misma búsqueda por el `Canvas`; antes hay que confirmar la clase, el estado y que la secuencia no dependa de él. La tabla
de resultados (contadores con bandera) no se toca.

### Confirmación manual del usuario (2026-12-25)
El usuario probó a mano y reporta que todo funciona, incluidas la captura y la detección de disputa en una partida normal (sin
ayuda de prueba). El log de la sesión nueva (hasta las 18:16:09) muestra una partida KotH (regla 9, de 18:12:14 a
18:15:14, ganador 2, pantalla de resultados), sin cierres, sin "unity release guard", sin avisos de KFHUD y sin errores de audio.
Hay 6 `NullReferenceException` en `CharacterBase.UnzipDamageInfo` (RPC de Photon), sin frames de libkfpatch; `RELEASE_2.11.7_CHECKLIST.md` ya la da por conocida y no fatal. El log no muestra
si hubo disputa: eso es lo que reporta el usuario.

### Arranque: "Communication Error"
El fallo de la etapa 1 (`timeline/gameready/gr_00702_03.unity3d`) no se reprodujo en esta sesión: varios arranques seguidos sin
error, con el archivo servido siempre con 200 (37806 bytes). No se comparó con un APK/catálogo sin nuestro bundle.

## iOS

La etapa 2 es código de libkfpatch para Android (RVAs de `libil2cpp.so`); no hay nada portado a iOS y no hay jugadores de iOS.

Este bundle es solo Android (BuildTarget 13) y no sirve para iOS. El catálogo iOS
(`catalog-ios-12346.json`, revisión de cable 47, sin relación con la 47 de Android) no lee
`title-minimum.json` y no cambia. iOS necesitará un bundle propio con target iOS, su entrada en
el generador del snapshot iOS y los pines de conteo actualizados.

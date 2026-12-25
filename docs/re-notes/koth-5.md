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

- El temporizador real está más abajo que la maqueta (aprox. y 149..180 unidades a 16:9), así que las barras
  (y 98..126) quedan encima de él y no a sus lados. No se han movido las piezas.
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
- **No probado:** una captura real de zona reflejada en las barras. En las partidas observadas las barras se
  quedaron en 0 %; la ruta `kf_koth_view` -> barras solo se ha visto en reposo, y
  `kf_koth_final_view` no se ha visto en pantalla. Se intentó con el centro de zona movido
  (`KF_KOTH_DIAG`), pero el mapa cambia en cada partida.

### Restos de bandera todavía visibles en KotH

- Bajo el efecto de confusión de un Kicker enemigo aparecen banderas junto a los retratos, sobre el
  indicador de compañero y en el minimapa, con líneas a la meta (`rel-koth2-10.png`).
- Los marcadores "G" del minimapa (se mantienen a propósito).

### Sin resolver

- En un segundo arranque de la app en el emulador local, el cliente vuelve a pedir
  `timeline/gameready/gr_00702_03.unity3d` (36,92 KB) y muestra "Communication Error". La entrada del
  catálogo no la cambia esta rama; causa desconocida.
- Las dos pruebas `IosResourceCatalogTests` fallan en esta máquina porque falta
  `.local/Fenix-2.11.807.apk`.

## iOS

Este bundle es solo Android (BuildTarget 13) y no sirve para iOS. El catálogo iOS
(`catalog-ios-12346.json`, revisión de cable 47, sin relación con la 47 de Android) no lee
`title-minimum.json` y no cambia. iOS necesitará un bundle propio con target iOS, su entrada en
el generador del snapshot iOS y los pines de conteo actualizados.

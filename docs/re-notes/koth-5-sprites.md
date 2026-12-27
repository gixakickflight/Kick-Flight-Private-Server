# KotH fase 5, paso 3: cargar un sprite propio desde libkfpatch (2026-12-25)

Emulador: AVD `KickFlight_VPSTest` en modo `-read-only` (320x640), API y Photon locales, partidas con bots. Nada contra producción.
Código: `src/native/kfpatch/hooks_kothhud.c`, llamado desde el hook existente de `TimeView.SetTime` (slot 26). Sin hooks ni caves nuevos.

## Resultado A (embebido): funciona

Recorrido probado: bytes del bundle en libkfpatch -> des-ofuscar -> `byte[]` -> `AssetBundle.LoadFromMemory` 0x319BCB8 ->
`LoadAsset(clave, Sprite)` 0x319BDA0 -> `Unload(false)` -> GC handle -> GameObject + Image hijo de `TimeView`, 56x56.

- El sprite se ve con su forma y transparencia (corona sobre aro; el suelo se ve a través).
- Dos partidas KotH seguidas en el mismo proceso: aparece una sola vez en cada una (`icons_under_view=1`). En la segunda se
  vuelve a cargar el bundle (el sprite de la anterior ya no estaba vivo).
- Partida Flag Flight (no KotH): `koth=0`, sin sprite, HUD normal.
- Clave del asset: `assets/colorful/assetbundleresources/ui/koth/koth_icon_zone_bold.png`.

**El `.bundle` commiteado no se puede cargar tal cual.** Está en el formato servido (ofuscado, como los demás de Octo). Con los
bytes crudos `LoadFromMemory` devuelve null (`Failed to decompress data for the AssetBundle 'Memory'`) y `LoadFromFileAsync`
también (`Unable to read header from archive file`). La transformación es la de `octo_to_unityfs`
(`scripts/build-action-asset-bundles.py`): los primeros 7 bytes son `UnityFS` XOR `6F 0F FA 46 D3 28 3A`; el archivo plano es
`"Uni" + datos[7:]` con el byte 55 invertido. `hooks_kothhud.c` la aplica en memoria.

El respaldo por archivo (`LoadFromFileAsync` en `files/`) está implementado, pero solo se ejercitó con los bytes ofuscados; con
el bundle des-ofuscado no se llegó a usar.

**Posición.** El transform de `TimeView` (`Time`) queda cerca del centro de la pantalla, no en el reloj visible. Con offset local
y=-80 el icono quedó en (160,377); con y=-300 en (160,468). El HUD real debe colgarse de `Canvas` con anclas propias (como hace
`hooks_pinghud.c`) y no confiar en offsets relativos a `Time`.

## Resultado B (servido por el catálogo): funciona, con límites

Solo compila con `KF_KOTHHUD_SERVED=1`. Bundle `ui/koth/koth_ui.unity3d` (octoId 5399, `/cdn/wgMQYB`, revisión 47); el API
registró la descarga (200, 117951 bytes) antes de la batalla.

1. `ResourceManager.IsAssetBundleExists(nombre)` 0x1A83638 (solo mira el catálogo).
2. `ResourceManager.LoadAssetBundle(nombre, null, null, 0)` 0x1A820DC (devuelve id).
3. **Señal de finalización:** sondear `Octo.Asset.AssetBundleManager.IsLoaded(nombre)` 0x1F087E4 una vez por tick. La instancia es
   `Octo.OctoManager` static_fields (+0xB8 de la clase) +0x98.
4. Obtener el `AssetBundle`: `_assetList` (manager +0x18) -> `TryGetValue` por `il2cpp_runtime_invoke` -> `AssetBundleData` +0x20.
5. `LoadAsset` con la misma clave que en A.

Dos partidas KotH seguidas: el icono servido aparece una vez en cada una, junto al embebido. `IsLoaded` fue verdadero en el primer
sondeo (un tick después de pedirlo).

Sin probar o sin resolver:
- Descarga bajo demanda (el bundle ya estaba en caché por el tag `common`).
- Ciclo de vida: cada partida hace un `LoadAssetBundle` y nunca llama a `UnloadAssetBundle` (0x1A82A0C). No se sabe cómo trata el
  juego `destroyFlag=0` al cambiar de escena. 1C debe decidir la liberación.
- No conviene tener cargados a la vez el bundle embebido y el servido (mismo nombre CAB; Unity rechaza el segundo). En la prueba
  no ocurrió, porque A hace `Unload(false)` antes de pedir B y en la segunda partida la carga embebida volvió a funcionar. Si 1C
  deja el bundle servido cargado en los menús, la batalla debe usar una sola de las dos vías.

## Para 1C: `LoadManager.LoadSprite` (análisis estático, sin probar en el dispositivo)

`Colorful.LoadManager.LoadSprite(path, Image, callback, destroyFlag, isFront)` 0x16E22A4 recibe una sola ruta y ningún nombre de
asset. El nombre del bundle sale de esa ruta (se le añade `.unity3d` si falta). Por tanto, `LoadSprite("ui/koth/koth_icon_zone")`
pediría `ui/koth/koth_icon_zone.unity3d`, que no está en el catálogo, y no encontraría el sprite dentro de `koth_ui.unity3d`.
La parte que elige el asset dentro del bundle no se trazó.

- Si 1C quiere usar `LoadSprite` o las vistas del juego que lo usan: **un bundle por sprite**, `ui/koth/<nombre>.unity3d` con clave
  `assets/colorful/assetbundleresources/ui/koth/<nombre>.png` (inferencia: verificar con un sprite antes de generar los nueve).
- Si 1C carga desde código nativo: el bundle compartido actual sirve con los pasos 1 a 5 de arriba.

## Estabilidad

Sin ninguna señal fatal en el emulador en las pruebas. Partidas que llegaron a la pantalla de resultados: 6 (1 KotH con la carga
fallida, 1 Flag Flight, 2 KotH con A, 2 KotH con A+B). Otras 2 se cortaron a propósito reinstalando el APK. No apareció el
cierre de las notas de la fase 4, así que no se hizo la comparación con la función desactivada (`KF_KOTHHUD_OFF=1`, compilable,
no probado).

## Entorno local para repetirlo desde un worktree

El API necesita, además del repo: `Kick-Flight-Assets` como hermano del worktree, `.local/localize-bundles` y
`.local/weapon-costume-fallbacks` del checkout principal (sin ellos el cliente limpio falla en la descarga con 404), y
`ASPNETCORE_CONTENTROOT` temporal para no escribir `data/users`.

Capturas y logs `KFHUD`: `.local/artifacts/koth-5/` de este worktree.

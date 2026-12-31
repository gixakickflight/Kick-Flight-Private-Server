# Language choice (Android, 2.11.0 base)

Players can choose English, Japanese, Chinese, Spanish and Portuguese only. Patch: `LANGUAGE_PATCHES_ARM64` in
`scripts/patch-il2cpp-endpoints.py`; test: `tests/test_language_choice_patch.py`.

## How the client picks a language

- `GRE.LanguageType`: None=-1, English=0, Japanese=1, TraditionalChinese=2, Korean=3, French=4, German=5, Spanish=6,
  Portuguese=7.
- The only chooser is Settings > Language (`LanguageListWindow`). Its rows are built in code from the enum:
  `LanguageListWindowContent.Initialize` (0x16D54F0) sets the count, `OnUpdateCell` (0x16D5760) maps row to language.
  The prefab holds only a scroller, so server data and asset bundles cannot hide a row. There is no chooser on the title
  screen or first launch.
- Saved value: `ArchiveData._languageType` (+0x8C) in the local archive. First launch maps `Application.systemLanguage`
  with `SystemLanguageExtensions.GetLanguageCode` (0x1CB50C8).
- Readers: `LocalizeManager.get_LanguageType` (0x178F4F4; UI text, fonts, request headers, chat) and, directly,
  `ColorfulManager.GetUpdateAssetBundleNames` / `GetUpdateResourceNames` (download lists).

## Behavior for hidden languages

A device set to Korean, French or German starts in English. A saved ko/fr/de reads as English everywhere; the saved
value itself is not rewritten until the player picks a language. Chinese is kept: the client has one Chinese option
(`TraditionalChinese`, code `zh`, shown as 繁體中文), and device Chinese (simplified or traditional) maps to it as
before. There is no Simplified option: the built-in table `Localize/zh/BuiltinTranslation` is Traditional and the font
comes from the `font/localize/zh/font` bundle.

## Not covered

- armeabi-v7a: the 32-bit library in the APK is not patched (it only carries the HTTP patch).
- iOS: needs the same five changes located again in the Mach-O (`GetLanguageCode`, `get_LanguageType`,
  `LanguageListWindowContent.Initialize`/`OnUpdateCell`, the two `ColorfulManager` calls). No RVAs are mapped yet.

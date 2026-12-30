"""The client offers only English, Japanese, Chinese, Spanish and Portuguese (docs/re-notes/language-choice.md).

The rewritten instruction blocks are executed with Unicorn. The device-language and byte-guard tests also need the
original game library and are skipped without it: set KF_LIBIL2CPP, or keep base.apk in the repository root.
"""
import importlib.util
import os
import struct
import unittest
import zipfile
from pathlib import Path

try:
    import unicorn
    from unicorn import arm64_const as reg
except ImportError:  # pragma: no cover
    unicorn = None

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location("kf_patcher", ROOT / "scripts" / "patch-il2cpp-endpoints.py")
patcher = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(patcher)

PATCHES = {p["offset"]: p for p in patcher.LANGUAGE_PATCHES_ARM64}
GET_LANGUAGE_TYPE = 0x178F4F4
ALLOWED = (0, 1, 2, 6, 7)  # English, Japanese, TraditionalChinese, Spanish, Portuguese
HIDDEN = (3, 4, 5)  # Korean, French, German
STACK, DATA, RETURN = 0x10000000, 0x20000000, 0x30000000


def _library():
    path = os.environ.get("KF_LIBIL2CPP")
    if path:
        return Path(path).read_bytes()
    apk = ROOT / "base.apk"
    if apk.is_file():
        with zipfile.ZipFile(apk) as archive:
            return archive.read("lib/arm64-v8a/libil2cpp.so")
    return None


def _machine(address, code):
    mu = unicorn.Uc(unicorn.UC_ARCH_ARM64, unicorn.UC_MODE_ARM)
    page = address & ~0xFFF
    mu.mem_map(page, 0x2000)
    mu.mem_write(address, code)
    for base in (STACK, DATA, RETURN):
        mu.mem_map(base, 0x1000)
    mu.reg_write(reg.UC_ARM64_REG_SP, STACK + 0x800)
    return mu


def _w(mu, register):
    return struct.unpack("<i", struct.pack("<I", mu.reg_read(register) & 0xFFFFFFFF))[0]


class LanguageChoicePatchTest(unittest.TestCase):
    def test_patches_are_in_the_default_build(self):
        default = {p["offset"]: p for p in patcher.NATIVE_PATCHES["arm64-v8a"]}
        for offset, patch in PATCHES.items():
            self.assertIs(default[offset], patch)
            self.assertEqual(len(patch["expected"]), len(patch["replacement"]), patch["description"])

    def test_patches_do_not_overlap_other_patches(self):
        spans = sorted((p["offset"], p["offset"] + len(p["expected"]), p["description"])
                       for p in patcher.NATIVE_PATCHES["arm64-v8a"])
        for offset, patch in PATCHES.items():
            end = offset + len(patch["expected"])
            clashes = [d for start, stop, d in spans if start < end and offset < stop and d != patch["description"]]
            self.assertEqual([], clashes)

    def test_list_has_five_cells(self):
        word = struct.unpack("<I", PATCHES[0x16D5528]["replacement"])[0]
        self.assertEqual(0x528000A8, word)  # movz w8, #5

    @unittest.skipIf(unicorn is None, "unicorn not installed")
    def test_saved_language_reads_as_english_only_when_hidden(self):
        block = PATCHES[0x178F550]["replacement"]
        for saved in range(-1, 9):
            mu = _machine(0x178F550, block)
            mu.mem_write(DATA + 0x8C, struct.pack("<i", saved))
            mu.mem_write(STACK + 0x800, struct.pack("<QQQQ", 0x1234, 0, 0, RETURN))  # x19, pad, x29, x30
            mu.reg_write(reg.UC_ARM64_REG_X19, DATA)
            mu.emu_start(0x178F550, RETURN)
            self.assertEqual(0 if saved in HIDDEN else saved, _w(mu, reg.UC_ARM64_REG_W0), saved)
            self.assertEqual(0x1234, mu.reg_read(reg.UC_ARM64_REG_X19))
            self.assertEqual(STACK + 0x820, mu.reg_read(reg.UC_ARM64_REG_SP))
            self.assertEqual(saved, struct.unpack("<i", bytes(mu.mem_read(DATA + 0x8C, 4)))[0])

    @unittest.skipIf(unicorn is None, "unicorn not installed")
    def test_cells_list_the_five_allowed_languages(self):
        block = PATCHES[0x16D57B8]["replacement"]
        start, end = 0x16D57B8, 0x16D57EC
        self.assertEqual(end - start, len(block))
        for current in ALLOWED:
            listed = [current]  # cell 0 keeps the game's own path
            for cell in (1, 2, 3, 4):
                mu = _machine(start, block)
                mu.mem_map(GET_LANGUAGE_TYPE & ~0xFFF, 0x1000)
                stub = struct.pack("<II", 0x52800000 | (current << 5), 0xD65F03C0)  # movz w0, #current; ret
                mu.mem_write(GET_LANGUAGE_TYPE, stub)
                mu.reg_write(reg.UC_ARM64_REG_X19, DATA)
                mu.reg_write(reg.UC_ARM64_REG_W21, cell)
                mu.emu_start(start, end)
                self.assertEqual(DATA, mu.reg_read(reg.UC_ARM64_REG_X19))
                listed.append(_w(mu, reg.UC_ARM64_REG_W21))
            self.assertEqual(sorted(ALLOWED), sorted(listed), current)
            self.assertEqual(listed[1:], sorted(listed[1:]))

    @unittest.skipIf(_library() is None, "original libil2cpp.so not available")
    def test_byte_guards_match_the_original_library(self):
        library = _library()
        for offset, patch in PATCHES.items():
            found = library[offset:offset + len(patch["expected"])]
            self.assertEqual(patch["expected"], found, patch["description"])

    @unittest.skipIf(unicorn is None or _library() is None, "needs unicorn and the original libil2cpp.so")
    def test_device_language_maps_to_an_offered_language(self):
        start, size = 0x1CB50C8, 0x84
        code = bytearray(_library()[start:start + size])
        for offset, patch in PATCHES.items():
            if start <= offset < start + size:
                code[offset - start:offset - start + len(patch["replacement"])] = patch["replacement"]
        # UnityEngine.SystemLanguage: Japanese, Spanish, Portuguese, Chinese, ChineseSimplified, ChineseTraditional
        expected = {22: 1, 34: 6, 28: 7, 6: 2, 40: 2, 41: 2}
        for system_language in range(0, 43):
            mu = _machine(start, bytes(code))
            mu.reg_write(reg.UC_ARM64_REG_W0, system_language)
            mu.reg_write(reg.UC_ARM64_REG_X30, RETURN)
            mu.emu_start(start, RETURN)
            self.assertEqual(expected.get(system_language, 0), _w(mu, reg.UC_ARM64_REG_W0), system_language)


if __name__ == "__main__":
    unittest.main()

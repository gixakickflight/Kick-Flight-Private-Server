from __future__ import annotations

import importlib.util
from pathlib import Path
import struct
import tempfile
import unittest
import zipfile

SCRIPT = Path(__file__).resolve().parents[1] / "scripts" / "validate-apk-artifact.py"
spec = importlib.util.spec_from_file_location("validate_apk_artifact", SCRIPT)
validator = importlib.util.module_from_spec(spec)
assert spec.loader is not None
spec.loader.exec_module(validator)


def _build_mock_elf_arm64() -> bytes:
    # 20 bytes minimum: \x7fELF, class=2, data=1, version=1, osabi=0, pad=8, type=3(ET_DYN), machine=183(AArch64)
    header = bytearray(20)
    header[:4] = b"\x7fELF"
    header[4] = 2  # 64-bit
    header[5] = 1  # 2's complement, little endian
    header[6] = 1  # EV_CURRENT
    struct.pack_into("<H", header, 16, 3)    # ET_DYN
    struct.pack_into("<H", header, 18, 183)  # EM_AARCH64
    return bytes(header)


def _build_release_elf(skip: str = "") -> bytes:
    """Mock ELF carrying every required client patch, except those whose description contains `skip`."""
    patches = validator.required_client_patches()
    data = bytearray(max(p["offset"] + len(p["replacement"]) for p in patches))
    data[:20] = _build_mock_elf_arm64()
    for p in patches:
        if not (skip and skip in p["description"]):
            data[p["offset"]:p["offset"] + len(p["replacement"])] = p["replacement"]
    return bytes(data)


class ValidateApkArtifactTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp_dir = tempfile.TemporaryDirectory()
        self.temp_path = Path(self.temp_dir.name)

    def tearDown(self) -> None:
        self.temp_dir.cleanup()

    def _create_mock_apk(
        self,
        name: str = "test.apk",
        include_manifest: bool = True,
        include_dex: bool = True,
        include_so: bool = True,
        so_bytes: bytes | None = None,
        include_meta: bool = True,
        pad_size: int = 100,
    ) -> Path:
        apk_path = self.temp_path / name
        with zipfile.ZipFile(apk_path, "w", zipfile.ZIP_DEFLATED) as zf:
            if include_manifest:
                zf.writestr("AndroidManifest.xml", b"<manifest/>")
            if include_dex:
                zf.writestr("classes.dex", b"dex\n035\x00")
            if include_so:
                zf.writestr("lib/arm64-v8a/libil2cpp.so", so_bytes if so_bytes is not None else _build_release_elf())
            if include_meta:
                zf.writestr("META-INF/MANIFEST.MF", b"Manifest-Version: 1.0\n")
            if pad_size > 0:
                zf.writestr("assets/dummy.dat", b"0" * pad_size)
        return apk_path

    def test_valid_mock_apk_passes(self) -> None:
        apk = self._create_mock_apk()
        sha = validator.sha256_file(apk)
        # Should not raise
        validator.validate_apk(apk, expected_sha256=sha, min_bytes=50)

    def test_missing_file_raises_system_exit(self) -> None:
        missing = self.temp_path / "missing.apk"
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(missing, min_bytes=10)
        self.assertIn("does not exist", str(ctx.exception))

    def test_size_too_small_raises_system_exit(self) -> None:
        apk = self._create_mock_apk(pad_size=0)
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=10_000_000)
        self.assertIn("too small", str(ctx.exception))

    def test_missing_manifest_raises_system_exit(self) -> None:
        apk = self._create_mock_apk(include_manifest=False)
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("missing required member: AndroidManifest.xml", str(ctx.exception))

    def test_missing_dex_raises_system_exit(self) -> None:
        apk = self._create_mock_apk(include_dex=False)
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("missing required member: classes.dex", str(ctx.exception))

    def test_missing_so_raises_system_exit(self) -> None:
        apk = self._create_mock_apk(include_so=False)
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("missing required member: lib/arm64-v8a/libil2cpp.so", str(ctx.exception))

    def test_invalid_elf_magic_raises_system_exit(self) -> None:
        apk = self._create_mock_apk(so_bytes=b"NOT_AN_ELF_BINARY_DATA")
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("missing ELF magic", str(ctx.exception))

    def test_wrong_elf_architecture_raises_system_exit(self) -> None:
        bad_header = bytearray(_build_mock_elf_arm64())
        struct.pack_into("<H", bad_header, 18, 62)  # EM_X86_64 = 62
        apk = self._create_mock_apk(so_bytes=bytes(bad_header))
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("machine type 62 != 183", str(ctx.exception))

    def test_missing_meta_inf_raises_system_exit(self) -> None:
        apk = self._create_mock_apk(include_meta=False)
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("missing META-INF", str(ctx.exception))

    def test_sha256_mismatch_raises_system_exit(self) -> None:
        apk = self._create_mock_apk()
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, expected_sha256="bad" * 21 + "b", min_bytes=50)
        self.assertIn("SHA-256 mismatch", str(ctx.exception))

    def test_apk_with_visible_disc_exchange_is_rejected(self) -> None:
        apk = self._create_mock_apk(so_bytes=_build_release_elf(skip="ShopDiscScroller"))
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("ShopDiscScroller.GetNumberOfCells", str(ctx.exception))

    def test_apk_with_all_languages_is_rejected(self) -> None:
        apk = self._create_mock_apk(so_bytes=_build_release_elf(skip="LanguageListWindowContent"))
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("5 language cells", str(ctx.exception))

    def test_apk_with_kick_point_exchange_header_is_rejected(self) -> None:
        apk = self._create_mock_apk(so_bytes=_build_release_elf(skip="_kickPointGroup hidden"))
        with self.assertRaises(SystemExit) as ctx:
            validator.validate_apk(apk, min_bytes=50)
        self.assertIn("_kickPointGroup hidden", str(ctx.exception))

    def test_normal_build_patch_set_includes_required_patches(self) -> None:
        spec = importlib.util.spec_from_file_location(
            "patch_il2cpp_endpoints", SCRIPT.with_name("patch-il2cpp-endpoints.py"))
        patcher = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(patcher)
        offsets = [p["offset"] for p in patcher.NATIVE_PATCHES["arm64-v8a"]]
        for patch in validator.required_client_patches():
            self.assertEqual(offsets.count(patch["offset"]), 1, patch["description"])

    def test_published_release_from_before_the_check_passes(self) -> None:
        apk = self._create_mock_apk(so_bytes=_build_mock_elf_arm64())
        original = validator.PRE_FEATURE_RELEASE_SHA256
        validator.PRE_FEATURE_RELEASE_SHA256 = frozenset({validator.sha256_file(apk)})
        try:
            validator.validate_apk(apk, min_bytes=50)
        finally:
            validator.PRE_FEATURE_RELEASE_SHA256 = original


if __name__ == "__main__":
    unittest.main()

// Android AssetBundle with the KotH HUD sprites, embedded in libkfpatch (hooks_kothhud.c).
// Source: content/resources/ui-koth/, produced by scripts/build-koth-ui-bundle.py.
    .section .rodata
    .balign 16
    .globl kf_kothhud_bundle
    .hidden kf_kothhud_bundle
kf_kothhud_bundle:
    .incbin "4177674D515942_5199e48f29c6f9392e03d4a7f21a2e94.bundle"
    .globl kf_kothhud_bundle_end
    .hidden kf_kothhud_bundle_end
kf_kothhud_bundle_end:
    .section .note.GNU-stack, "", %progbits

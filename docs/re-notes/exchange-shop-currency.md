# Exchange tab: which currency the client draws

Artifact: `lib/arm64-v8a/libil2cpp.so` of the 2.11.900 gears test APK (head `204be7e`), sha256
`20ece420e8fcbc2d6a08ca1b16e6d5431b0c25fe7b54523416846a9312816ab2`, 74161912 bytes. Names and field offsets come
from the 2.11.0 dump. Static reading, plus the on-device screenshots of the published client.

`GoodsType`: JetCoinFree=101, JetCoinPaid=102, JetCoinFreeOrPaid=103, DiscFragment=303, KickPoint=701.
`GoodsShopType`: DiscForce=1, Exchange=2, DiscFragmentConversion=3.

| Screen part | Chosen by | Server can change it |
| :--- | :--- | :--- |
| Confirm popup, cost icon | `ExchangeConfirmWindow.SetData` `0x17AB4E4`: `_costKpIcons` if `CostGoodsType == 701`, else `_costIcons` (`0x17AB9B8`, `0x17ABA88`); both are static prefab sprites | No (101 draws the disc fragment); patched in the APK, below |
| Confirm popup, message | same method: `exchangeComfirm.discMessage` if 303, else `exchangeConfirm.message` | Text only |
| "Insufficient" popup | `ShopExchangeCellView.<>c.<SetData>b__16_5` `0x14BC0E8`: always `common.lackKickPoint` | Text only |
| Balance and price colour | `GoodsUtil.GetItemAmount(CostGoodsId)` in `SetData` `0x14BAC20` | Yes, already correct |
| Row price icon | `SetData` touches no cost icon; green KP image (static sprite in the cell prefab) | No; patched in the APK, below |
| Tab header icon and "owned" | Exchange tab's Kick Point group (`SetKickPoint` `0x14B8BD8`; toggled by `ChangeTab`) | No; patched in the APK, below |

No other tab draws a `GoodsShopProduct` in a confirmed way: Disc and Kicker tabs are fed by gacha groups, and no
consumer of `GoodsShopType` 1 or 3 was found. So the chip product stays in the Exchange tab, and the two text keys
above name Jet Coin. Nothing the server sells costs Kick Points. If a Kick Point product is ever listed, or a listed
product gets a purchase limit, revisit these texts and `exchange.limit`.

`exchange.limit` is drawn without a number for the unlimited product (`limitedCount` 0, `purchasableCount` 9999), so
it reads "No limit" (the `gear_chip.10` offer in kf-otomo's `economy.shop.json` has `limit.count` 0; the test fake
gives every offer a limit of 3). The hide condition of the label is unresolved.

## Client patch (static verification only; the confirmation part not yet seen on a device)

No part needs a hook or a served bundle: no libkfpatch code, no catalog revision bump. The published 2.11.900
keeps the old icons, since everything here lives inside the APK.

**Confirmation popup.** `ExchangeConfirmWindow` is one prefab (`resources.assets`), opened by
`ShopExchangeCellView.<SetData>b__7` `0x14BC314` and by `DiscExchangeCellView.<SetData>b__5` `0x1630994` (disc-fragment
exchange, cost type 303, hidden in new builds). Its icons are static: `_costIcons` (+0x88) draw
`thumbnail_disc_fragment_small` (794; Images 29765 and 25000, in the button and the owned bar) and `_costKpIcons`
(+0x90) draw `icon_kp_small` (859; Images 27175 and 28625). `SetData` only `SetActive`s one array. An earlier version
of this note said cost type 101 already drew the Jet Coin; that was wrong (seen on device).

The icon follows the cost type with two immediates in `SHOP_CURRENCY_PATCHES_ARM64`, `cmp w22,#701` ->
`cmp w22,#303` at `0x17AB9B8` (`_costIcons` active if not equal) and `0x17ABA88` (`_costKpIcons` active if equal).
`patch-shop-exchange-icon.py` then puts the Jet Coin (755) in `_costIcons` and the fragment (794) in `_costKpIcons`,
raising the two KpIcon RectTransforms (19996, 18763) from 46 to 53. So 303 draws the fragment (at the smaller KpIcon
size) and every other type, 701 included, draws the Jet Coin; nothing sold costs Kick Points. The 303 message
compare (`0x17AB5A4`, register `w27`) is separate and untouched.

**Header**, `scripts/patch-il2cpp-endpoints.py` `SHOP_CURRENCY_PATCHES_ARM64` (byte-guarded, arm64).
`ShopDisplayView.ChangeTab` `0x14B8FC0` holds the tab in `w19` (Disc 0, Kicker 1, Exchange 3) and toggles
`_jetCoinGroup` (+0x68, GameObject `View/Base/BaseTop`) and `_kickPointGroup` (+0x98, `View/Base/ExchangeTop`).

| RVA | Old | New | Effect |
| :--- | :--- | :--- | :--- |
| `0x14B905C` | `cmp w19,#0` | `eon w1,w19,w19,lsr #1` | Jet Coin group for tab 0 and 3 |
| `0x14B9060` | `cset w1,eq` | `and w1,w1,#1` | (1 and 2 stay hidden) |
| `0x14B9084` | `cset w1,eq` | `mov w1,#0` | Kick Point group never shown |

The flags of the removed `cmp` have no consumer before the next `cmp` at `0x14B9080`. The balance needs no code:
`ShopDisplayPresenter.OnUpdate` `0x14B41C4` calls `ShopDisplayModel.UpdateInfo` `0x14B6D14` on any tab, which reads
the Jet Coin amounts and feeds `SetJetCoinFree` / `SetJetCoinPaid`. `ExchangeTop` also carries the Kick Point info
button and reset line, which go away with it. `BaseTop` brings its own add button, as on the Disc tab (`Rank`, its
child, has a separate toggle and stays Disc-only).

**Row icon**, `scripts/patch-shop-exchange-icon.py` (UnityPy, run by both APK build scripts). In
`assets/bin/Data/data.unity3d`, `sharedassets3.assets`: Image 2323 (`ShopExchangeCell/Base/Button/LayoutGroup/Icon`)
`m_Sprite` goes from `icon_kp_small` (`resources.assets` 859, 53x46) to `thumbnail_jet_coin_small` (755, square, same
atlas), and its RectTransform 1677 height from 46 to 53. After the repack only those two objects and the six of the
confirmation popup differ.
`validate-apk-artifact.py` requires the code words and the five patched Image objects (stdlib decoder, no UnityPy);
the published 2.11.900 stays exempt by SHA-256.

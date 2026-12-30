# Exchange tab: which currency the client draws

Artifact: `lib/arm64-v8a/libil2cpp.so` of the 2.11.900 gears test APK (head `204be7e`), sha256
`20ece420e8fcbc2d6a08ca1b16e6d5431b0c25fe7b54523416846a9312816ab2`, 74161912 bytes. Names and field offsets come
from the 2.11.0 dump. Static reading, plus the on-device screenshots of the published client.

`GoodsType`: JetCoinFree=101, JetCoinPaid=102, JetCoinFreeOrPaid=103, DiscFragment=303, KickPoint=701.
`GoodsShopType`: DiscForce=1, Exchange=2, DiscFragmentConversion=3.

| Screen part | Chosen by | Server can change it |
| :--- | :--- | :--- |
| Confirm popup, cost icon | `ExchangeConfirmWindow.SetData` `0x17AB4E4`: `_costKpIcons` if `CostGoodsType == 701`, else `_costIcons` (`0x17AB9C8`-`0x17ABAB8`) | Yes, `costGoodsType` (101 already draws Jet Coin) |
| Confirm popup, message | same method: `exchangeComfirm.discMessage` if 303, else `exchangeConfirm.message` | Text only |
| "Insufficient" popup | `ShopExchangeCellView.<>c.<SetData>b__16_5` `0x14BC0E8`: always `common.lackKickPoint` | Text only |
| Balance and price colour | `GoodsUtil.GetItemAmount(CostGoodsId)` in `SetData` `0x14BAC20` | Yes, already correct |
| Row price icon | `SetData` touches no cost icon; green KP image (inferred: static in the cell prefab) | No |
| Tab header icon and "owned" | Exchange tab's Kick Point group (`SetKickPoint` `0x14B8BD8`; balance source not traced) | No served field found |

No other tab draws a `GoodsShopProduct` in a confirmed way: Disc and Kicker tabs are fed by gacha groups, and no
consumer of `GoodsShopType` 1 or 3 was found. So the chip product stays in the Exchange tab, and the two text keys
above name Jet Coin. Nothing the server sells costs Kick Points. If a Kick Point product is ever listed, or a listed
product gets a purchase limit, revisit these texts and `exchange.limit`.

`exchange.limit` is drawn without a number for the unlimited product (`limitedCount` 0, `purchasableCount` 9999), so
it reads "No limit" (the `gear_chip.10` offer in kf-otomo's `economy.shop.json` has `limit.count` 0; the test fake
gives every offer a limit of 3). The hide condition of the label is unresolved.

Fixing the row and header icons needs a client patch (libkfpatch): hook `ShopExchangeCellView.SetData` `0x14BAC20`
(the class has no field for the icon, so it has to be found among the cell's children and given the Jet Coin sprite)
and the Exchange branch of `ShopDisplayView.ChangeTab` `0x14B8FC0` (header group). Not implemented or prototyped.

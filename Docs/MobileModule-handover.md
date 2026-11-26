# 手機商店與道具：隊友怎麼接

這份給同一個 Unity 專案的隊友用。先拿到程式、Prefab 和網頁修改，再照下面操作；不是只傳三個 Prefab 就能放進別的專案。

**`_flow test/MainGame` 和 `Haohao_MainGame` 都已接好金錢、商店及道具管理器。** 正常 flow 使用 `_flow test/MainGame`；下面 SessionLauncher 的步驟是 Haohao 測試場景的獨立驗收入口。

## 1. 要拖哪三個物件

先停止 Play。在 Project 找到下面三個 Prefab，全部拖到目標場景的 **ServerOnly** 底下：

```text
Assets/_Project/Prefabs/Economy/MoneyManager.prefab
Assets/_Project/Prefabs/Economy/ShopManager.prefab
Assets/_Project/Prefabs/Items/ItemUseManager.prefab
```

已經有的就沿用，不要再放第二份。四種道具已經在 ItemUseManager 裡配好，不用再把四顆球拖到場上。

## 2. 把五個欄位填好

下面要拖的都是 **Hierarchy 裡剛放好的物件**，不是 Project 裡的 Prefab。

| 點選哪個物件／元件 | Inspector 欄位 | 從 Hierarchy 拖什麼進去 |
| --- | --- | --- |
| ShopManager | Money Manager | MoneyManager |
| ItemUseManager | Shop Manager | ShopManager |
| CCTV View Switcher 元件 | Money Manager | MoneyManager |
| CCTV View Switcher 元件 | Shop Manager | ShopManager |
| CCTV View Switcher 元件 | Item Use Manager | ItemUseManager |

**CCTV View Switcher 是 Inspector 裡的元件名稱。** 目前 Haohao 測試場景直接點 **ServerOnly → CCTV Points** 就能看到。其他場景的物件也可能叫 `CCTV Viewer ...`，以 Inspector 元件為準；不用再新增 CCTV 或再掛一份管理器。

填好後按 **Ctrl＋S 儲存場景**。不用按 Apply All，也不要把這些場景物件存回共用 CCTV Prefab。

## 3. 怎麼測試

### 先開網頁服務

如果服務已經在跑，就不用重開。否則在專案根目錄開終端機，執行：

```powershell
cd WebApp
npm start
```

### 再開 Unity 主機

1. 開測試用的 `Assets/_Project/Scenes/_ALPHA_DEMO/Menu.unity`，按 Play。
2. 在 Hierarchy 找到執行中的 **SessionLauncher**。
3. 啟動主機前，把 Inspector 的 **Network Scene Path** 填成：

   ```text
   Assets/_Project/Scenes/Haohao_test_scene/Haohao_MainGame.unity
   ```

4. 按 **Start Local Dedicated Server**。不要按 Start Farm，它目前仍指向舊場景路徑。

以上是已接好的測試場景入口。測自己接好的其他場景時，改填那個場景的路徑，並確認它已加入 Build Settings。這個欄位只在 Play 中改，不要存回 Menu。

### 最後開手機頁面

電腦瀏覽器開 [監視器網頁](http://127.0.0.1/receiver/live.html)，輸入暱稱，再按 **加入玩家**。買道具和射擊要進玩家房；聊天兩邊都可以。更新程式後，請重開 Unity 的 Play，讓主機載入新程式。

實體手機要跟電腦在同一個網路，把網址中的 `127.0.0.1` 換成電腦的區網 IP；電腦的防火牆也要允許連線。

照這個順序試：

1. 等餘額增加。目前測試設定是每秒加 10,000。
2. 買一件道具。餘額應扣掉商品價格，持有數量加一。
3. 在物品欄選取道具，再點監視器影片中的 NPC。應射出球體、數量減一，命中後顯示結果。
4. 射空也會消耗一份；最後一份用完會自動取消選取。沒有庫存時不能使用。
5. 另開[舊版監視器網頁](http://127.0.0.1/receiver/index.html)，輸入另一個暱稱，再加入玩家房。第二頁應有自己的餘額和庫存。
6. 關閉第一頁再重連。它應重新開始，第二頁不受影響。現在沒有存檔，所以斷線後不保留庫存。

## 4. 瘋狂模式怎麼接、怎麼測

**不用再掛管理器。** 原本五個欄位接好後，用同一個 **CCTV View Switcher** 進入瘋狂模式。

1. 先照上面連上網頁，等餘額夠用，也可以先買一件道具。
2. Unity 保持 Play，在 CCTV View Switcher 元件右上角的選單，選 **測試 → 進入瘋狂模式**。
3. 所有已連線網頁都應顯示「瘋狂模式、連發槍、100 元／發、收入暫停」。餘額不再自動增加；原本庫存保留，但不能買或使用一般道具。
4. **按住監視器影片連發，放開就停。** 每次成功發射扣 100 元，射空也扣；不到 100 元不能射，不扣庫存。
5. 試著切換監視器、切到其他視窗，或讓監視器過熱。連發都應停止，需要重新按住才能繼續。
6. 在同一元件選 **測試 → 結束本局**。網頁應顯示本局結束，不能再射，還在飛的球也會回收。

給負責遊戲流程的隊友：在決定進入瘋狂模式時，呼叫這個元件的 `EnterCrazyMode()`；勝負確定後，呼叫 `EndRound()`。**勝負判斷尚未接入，不能只切結算畫面卻忘了呼叫結束。**

這局進入瘋狂模式後不會切回一般模式；測下一局請停止 Play，再重新啟動主機。

連發間隔在 **ItemUseManager → Crazy Fire Interval** 調整，預設 0.2 秒。槍的速度、大小、傷害在 `Assets/_Project/Prefabs/Items/CrazyGunProjectile.prefab` 調整，沿用原本的球體碰撞，不是射線。

同步遠端後，網頁也會顯示蘋果收集進度。**看到「蘋果已收集完成」不代表已自動進入瘋狂模式或判定勝負**；遊戲流程仍要呼叫上面的兩個接口。

已用真實 Unity 與兩個 Chromium 頁面測過扣款、停收入、晚加入同步、結束停射及回收球。[同步後的測試紀錄](ItemUse.md#同步遠端後的驗證)。

## 5. 情報聊天室怎麼用

**不用拖新物件。** 更新 Unity 的 `CCTVViewSwitcher.cs` 和網頁後，沿用原本的 **ServerOnly → CCTV Points**。

1. 用兩個分頁開[監視器網頁](http://127.0.0.1/receiver/live.html)，各自輸入暱稱，一個按 **加入玩家**，另一個按 **當觀眾**。
2. 玩家送出「CCTV 02 有動靜」，觀眾應看到「玩家的暱稱：CCTV 02 有動靜」。再用觀眾分頁回覆，確認玩家也看得到觀眾的暱稱和訊息。
3. 聊天室只顯示即時訊息。每則最多 160 字，畫面最多保留 50 則。離開後再加入，就算使用同一個暱稱，也只會收到新訊息。留在房內的人不受影響。

### 系統公告：隊友怎麼接

**不用新增物件。** 在 Unity 主機的遊戲流程腳本加 `CCTVViewSwitcher` 引用，Inspector 拖入同場景 **ServerOnly → CCTV Points** 上的元件。

- **進入瘋狂模式**：照原本呼叫 `EnterCrazyMode()`。切換成功後，聊天室會自動顯示「【系統】已進入瘋狂模式！」，不用再手動送一次。
- **VR 玩家被抓**：主機確認該玩家正式淘汰時，呼叫 `cctv.BroadcastSystemMessage($"{playerName} 被抓了！")`。`cctv` 是上面拖好的元件，`playerName` 是主機知道的玩家顯示名稱。只在第一次確認淘汰時呼叫；扣血、斷線不算淘汰。VR 淘汰判定目前還沒接。

公告和一般聊天分開標示，當下在線的網頁玩家和觀眾都會收到，不補發。測試時，在 Unity 的 **CCTV View Switcher → ⋮ → 測試 → 進入瘋狂模式** 操作；玩家和觀眾的分頁都應收到一則公告，重複點不會再發。

## 6. 觀眾房和玩家房怎麼進

先在[入場畫面](http://127.0.0.1/receiver/live.html)輸入暱稱（最多 24 字），再按下面任一個按鈕：

- **當觀眾（FARM-WATCH）**：在影片上方選「獵人 1」或「獵人 2」，按鈕上會顯示暱稱。畫面跟著該獵人目前使用的 CCTV；獵人切台，觀眾也跟著切。觀眾可在共用聊天室留言，但不能操作獵人的鏡頭、買道具或射擊，也不會增加鏡頭熱度。
- **加入玩家（FARM-PLAY）**：保留原本的操作，最多兩個網頁連線。第三頁點「加入玩家」會跳出「玩家房已滿」，並留在入場畫面；可關掉提示後按「當觀眾」。

**怎麼測跟拍：** 開三個分頁，兩個加入玩家、一個當觀眾。讓兩位獵人選不同 CCTV，再到觀眾頁各按一次他們的暱稱，確認影片跟著換。讓正在跟拍的獵人離開，應改看另一位；兩位都離開就回到主鏡頭，仍可聊天。

兩個房號看同一場 Unity 遊戲，不影響 VR 的房號。**玩家可以隨時按「離開房間」，回到入口再按「當觀眾」**。房內沒有直接切換角色的按鈕。

玩家離開或關閉分頁便會釋出名額；離開的人日後也可以再按「加入玩家」，但同樣要有空位。分享給區網隊友時，把網址中的 `127.0.0.1` 換成主機電腦的區網 IP。

## 目前做了什麼、還沒做什麼

現在可以買道具、放進物品欄、選取後發射，並對 NPC 造成傷害；也可以由 Unity 切進瘋狂模式，改用每發付費的連發槍。

**四種道具目前都用球體測試。寶貝球還不能捕捉、狙擊槍還不是射線、炸彈還沒有範圍爆炸。** 投射物現在可與 `NetworkVRSheep` 根物件的實體 BoxCollider 碰撞，並透過 `NetworkWorld.TryEliminateVRPlayer` 觸發 VR 淘汰；此跨連線流程尚待重新 Play 驗收，也沒有專用的 VR 命中特效。

`Assets/_Project/Scenes/_flow test/MainGame.unity` 現在也已在 `ServerOnly` 下放入三個管理器，並將 ShopManager、ItemUseManager 和 CCTV View Switcher 的五個引用接到場景物件。場景中的 FruitManager 也已接到 CCTV View Switcher，收滿場景設定的水果時可呼叫 `EnterCrazyMode()`。`NetworkSceneSettings` 原本就指向此場景，正常 flow 不必再切到 Haohao 測試場景。`_flow test` 的商品測試價格與 Haohao 場景相同：10,000／10,000／59,900／59,900。

目前 `_flow test` 的 FruitManager 設定為 **3 顆**，且只有 3 個水果圖示；交接文件中的已確認玩法規則是 **5 顆**。這次整合保留場景原值，尚未把玩法與 UI 改成 5 顆。實體手機和 Safari 尚未完成驗收，先前測的是電腦 Chromium；`_flow test` 的實際連線流程仍需驗收。

## 想調整什麼，就看哪一份

- [改初始金額、每秒收入](MoneyManager.md)
- [改商品價格、測試購買](ShopManager.md)
- [改道具速度、傷害、大小；查看攻擊程式在哪裡](ItemUse.md)
- [前一次的測試紀錄](ItemUse.md#前一次的測試紀錄)

Haohao 測試場景的商品價格目前有乘 100；從 Project 新拖的 ShopManager 仍是原價。這是測試設定，不是正式平衡數值。

## 交給別人時要帶什麼

- Unity 程式、Prefab、場景及對應的 `.meta`，包含 Economy 的 `.asmdef`。
- 網頁端修改，以及 `package.json`、lockfile。不要只傳 Unity 物件，否則對方可能沒有物品欄和使用介面。
- 這份說明及上面的設定文件。

**不要傳或提交 `node_modules`、coverage。** 對方用套件清單安裝依賴。原本的 `WebApp/node_modules` 曾被 Git 追蹤，加入 ignore 不會自動解除追蹤；不要因此整包加入提交。

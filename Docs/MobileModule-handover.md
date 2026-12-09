# 手機商店與道具：隊友怎麼接

這份給同一個 Unity 專案的隊友用。先拿到程式、Prefab 和網頁修改，再照下面操作；不是只傳三個 Prefab 就能放進別的專案。

**正式 `MainGame` 和 `Haohao_MainGame` 都已接好金錢、商店、道具、CCTV 和圍欄。** 正常測試直接用正式 `MainGame`，不用切換場景設定。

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

### 每次開一局（ServerBootstrap）

1. 在 Unity 選 **LiveStock → Connection Test → Start Server**。預設房名是 `LIVESTOCK-DEV`，地區是 `asia`。
2. 戴頭盔時開 **Open VR Client Menu**；沒有頭盔時選 **Open VR Client Menu (no headset)**。**只開 Desktop Client 不能開始本局，至少要有一位存活的 VR 玩家。**
3. 在 **Join Fusion** 填伺服器顯示的房名及地區，再按 **CONNECT**。
4. 按 **F2** 切回 **LiveStock Server**。等 **Loaded: 1/1**（多位玩家時等全員就緒），先按 **Load MainGame**。
5. 地圖載入完成、**Start Game** 可按後再按下去，才算正式開始。測 CCTV 時讓 Unity 的 **Game** 分頁留在 Server 視角。

手機獵人和觀眾從下方的網頁加入，不使用 Unity 的 Desktop Client 選單。

### 第一次設定，或換房間／地圖時才改

1. 要用自己的測試房才改這一步。停止 Play，開 `Assets/_Project/Scenes/_flow test/ServerBootstrap.unity`，選 **ServerConnectionManager**，將 **Room Name** 改成 `Haohao_MainGame`，保留 **Region** 為 `asia`、**Start On Play** 勾選。房名不是場景路徑。
2. 在 `Assets/Resources/NetworkSceneSettings.asset` 的 **Main Game Scene** 欄位填下列路徑。這個場景已在 Build Profiles 的 Scene List 啟用。

   ```text
   Assets/_Project/Scenes/Haohao_test_scene/Haohao_MainGame.unity
   ```

3. Haohao 測試地圖沿用正式地圖的 **MapNetworkSetup → VRSpawnPoint**，並保留正式地圖的遊戲流程，不用再拖物件。若換成自己的地圖，確認裡面有啟用的 **Flow Scene Marker**，且 `Stage = 2`、`VR Spawn Point` 有指定；否則就算看得到地圖，**Start Game** 仍不會解鎖。

這兩項都是共用設定。測完把 **Room Name** 改回 `LIVESTOCK-DEV`、**Main Game Scene** 改回 `Assets/_Project/Scenes/_flow test/MainGame.unity`；不要提交本機測試值。

### 最後開手機頁面

電腦瀏覽器開 [監視器網頁](http://127.0.0.1/receiver/live.html)，輸入暱稱，再按 **加入玩家**。買道具和射擊要進玩家房；聊天兩邊都可以。更新程式後，請重開 Unity 的 Play，讓主機載入新程式。

**有餘額或聊天，但影片全黑？** 如果是用 Unity Editor 開主機，先點回 Unity 的 **Game** 分頁，讓它保持顯示，不要停在 **Scene**。Editor 切離 Game 時，WebRTC 可能停止送影格，聊天室和餘額仍會更新。切回 Game 後先看網頁畫面是否恢復，不用重開主機。

如果還要在 Unity 的 **Scene** 裡工作，把 **Game** 分頁拖出來成為獨立視窗，開主機時保持該視窗顯示，不要關閉或最小化。這樣可以在主視窗查看 Scene，同時在網頁切換 CCTV。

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

正式流程由 Unity 主機判定勝負；倒數歸零或最後一位 VR 淘汰時，CCTV 會自動停射並回收飛行中的球。不用再手動呼叫 `EndRound()`。要另外觸發瘋狂模式，可呼叫 `EnterCrazyMode()`。

這局進入瘋狂模式後不會切回一般模式；測下一局請停止 Play，再重新啟動主機。

連發間隔在 **ItemUseManager → Crazy Fire Interval** 調整，預設 0.2 秒。槍的速度、大小、傷害在 `Assets/_Project/Prefabs/Items/CrazyGunProjectile.prefab` 調整，沿用原本的球體碰撞，不是射線。

正式場景的 `FruitManager` 可在收滿它設定的水果時觸發瘋狂模式。蘋果進度和勝負是不同狀態；看到「蘋果已收集完成」不代表獵人已贏。

已用真實 Unity 與兩個 Chromium 頁面測過扣款、停收入、晚加入同步、結束停射及回收球。[同步後的測試紀錄](ItemUse.md#同步遠端後的驗證)。

## 5. 情報聊天室怎麼用

**不用拖新物件。** 更新 Unity 的 `CCTVViewSwitcher.cs` 和網頁後，沿用原本的 **ServerOnly → CCTV Points**。

1. 用兩個分頁開[監視器網頁](http://127.0.0.1/receiver/live.html)，各自輸入暱稱，一個按 **加入玩家**，另一個按 **當觀眾**。
2. 玩家送出「CCTV 02 有動靜」，觀眾應看到「玩家的暱稱：CCTV 02 有動靜」。再用觀眾分頁回覆，確認玩家也看得到觀眾的暱稱和訊息。
3. 聊天室只顯示即時訊息。每則最多 160 字，畫面最多保留 50 則。離開後再加入，就算使用同一個暱稱，也只會收到新訊息。留在房內的人不受影響。

### 系統公告

瘋狂模式和 VR 淘汰公告都已接好，不用拖新物件或再呼叫一次廣播。

- **進入瘋狂模式**：照原本呼叫 `EnterCrazyMode()`。切換成功後，聊天室會自動顯示「【系統】已進入瘋狂模式！」，不用再手動送一次。
- **VR 玩家被抓**：主機確認淘汰後，網頁獵人和觀眾各收到一則「【系統】VR 玩家 2 被抓了！」。VR 沒有暱稱欄，這裡顯示 Fusion 的玩家編號。沒命中、斷線或時間到都不會發這則公告。[雙 VR 驗收步驟](VR_Elimination_Spectator.md#雙-vr-怎麼測淘汰公告)

公告和一般聊天分開標示，當下在線的網頁玩家和觀眾都會收到，不補發。測試時，在 Unity 的 **CCTV View Switcher → ⋮ → 測試 → 進入瘋狂模式** 操作；玩家和觀眾的分頁都應收到一則公告，重複點不會再發。

## 6. 觀眾房和玩家房怎麼進

先在[入場畫面](http://127.0.0.1/receiver/live.html)輸入暱稱（最多 24 字），再按下面任一個按鈕：

- **當觀眾（FARM-WATCH）**：在影片上方選「獵人 1」或「獵人 2」，按鈕上會顯示暱稱。畫面跟著該獵人目前使用的 CCTV；獵人切台，觀眾也跟著切。觀眾可在共用聊天室留言，但不能操作獵人的鏡頭、買道具或射擊，也不會增加鏡頭熱度。
- **加入玩家（FARM-PLAY）**：保留原本的操作，最多兩個網頁連線。第三頁點「加入玩家」會跳出「玩家房已滿」，並留在入場畫面；可關掉提示後按「當觀眾」。

**怎麼測跟拍：** 開三個分頁，兩個加入玩家、一個當觀眾。讓兩位獵人選不同 CCTV，再到觀眾頁各按一次他們的暱稱，確認影片跟著換。讓正在跟拍的獵人離開，應改看另一位；兩位都離開就回到主鏡頭，仍可聊天。

兩個房號看同一場 Unity 遊戲，不影響 VR 的房號。**玩家可以隨時按「離開房間」，回到入口再按「當觀眾」**。房內沒有直接切換角色的按鈕。

玩家離開或關閉分頁便會釋出名額；離開的人日後也可以再按「加入玩家」，但同樣要有空位。分享給區網隊友時，把網址中的 `127.0.0.1` 換成主機電腦的區網 IP。

## 7. 切台暖機怎麼測

用獵人身分加入，選好道具，再切到另一台 CCTV。約 4 秒內影片會從暗而模糊逐步變亮、變清楚。暖機時游標顯示禁止、準星隱藏，不能射擊也不扣錢或道具。提示消失後才可再次射擊；瘋狂模式要重新按住才會連發。一位獵人切台不會鎖住另一位。

要調秒數，到 **ServerOnly → CCTV Points → CCTV View Switcher → Monitor rules → Switch Warmup**。這是射擊的等待時間，不是旁邊 `Switch Cooldown`（限制多久才能再切台）。暖機由 Unity 主機判斷，網頁只負責顯示。

## 8. 怎麼驗證聚光燈和 VR 警告

**正式 VR 客戶端已裝好佳霓的眼睛警告，不用拖元件。** 外觀在 `Assets/_Project/Prefabs/Multiplayer/WarningUI.prefab`；正式入口 `Menu_VRClient` 的 `PlayerGameplay` 持有引用。警告只讀自己角色同步的 `IsSpottedByCCTV`，不用在 VR 端再做 Raycast。

1. 開一局，讓 VR 羊走進獵人正在看的 CCTV 光錐。VR 會立刻看到 **You are seen!**，眼睛會逐漸張開；躲到有碰撞的牆後或走出光錐，警告就消失。
2. 只開觀眾網頁時燈不亮；兩位獵人同時照到時，只有一位切走，另一位仍照得到就繼續顯示。
3. 獵人切台後，光照判定會立刻生效，讓 VR 先收到警告。獵人約需暖機 4 秒，期間不能射擊。

想調光，到 **ServerOnly → CCTV Points → CCTV View Switcher → CCTV spotlight**。`Spotlight Occluders` 要包含用來擋光的牆和地形 Layer。

## 9. 滑鼠跟隨效果怎麼測

用電腦加入獵人房，把滑鼠移到 CCTV 畫面左右兩側。影片會輕微偏移，滑鼠離開就回正；點影片時仍以畫面上點到的位置瞄準。不用改 Unity 相機。觀眾、觸控、暖機、過熱，以及系統設為「減少動態效果」時都不晃。

## 10. 觀眾投票怎麼測

主機開局後，讓觀眾進房。每輪投票 **15 秒**，只有觀眾能投「要／不要」，每個連線一票；離房會撤票。平票、無票或「不要」較多都不生效。

**自動投票**預設關閉。在主機的「觀眾投票」面板勾選「系統自動發起投票」，再勾選可抽的題目。有觀眾時，每 **60 秒**自動開一輪，從開票時計算；到時間只會從當下可用的題目中隨機抽一個。

**手動開票**：Unity 的伺服器畫面按 **Start Game** 後，在「觀眾投票」面板選 **遮擋所有 CCTV 畫面** 或 **羊方多收集一顆蘋果**，再按 **發起投票**。面板找不到就按 **F10**。主機的 **Launch Vote** 按鈕也會發起目前選中的題目；投票進行中不能再開。

- **監視器干擾**：通過後奶蛙和牛來會遮住所有 CCTV 的視野，預設 **5 秒**。獵人仍可射擊、切台；切台不會避開干擾。過熱時優先顯示過熱提示。
- **追加蘋果**：通過後主機生成第四顆蘋果，羊方目標從 3 變 4；VR 顯示「觀眾追加一顆蘋果！」，網頁進度也更新。本局最多加一顆，收滿後不會重新打開任務。

主機和網頁一起更新即可，不用加物件。要挪追加蘋果位置，可調 **MapNetworkSetup → Audience Apple Position**。如果要自訂 VR 提示，從自己的 Runner 讀 `NetworkWorld.For(runner).RequiredFruitCount`，在數字增加時顯示。

圖片來源：[奶蛙叉腰立繪（linalg，MIT）](https://naiwa.meme/sticker/s044/)、[牛來（SigStick 上的 merry_comet0897 貼圖，已去背）](https://www.sigstick.com/pack/E0qwGhoSnSEBIez7t4Z9-%E7%89%9B%E4%BE%86)。牛來原作的再散布授權尚未確認，公開發佈前請先確認。

**真人 VR 驗收**：用實體頭顯加入同一個 Fusion 房間，獵人和觀眾各開一個網頁。在羊方尚未收滿前，等到「追加一顆蘋果」並投「要」。在頭顯確認提示與 `0/4`（已有進度時分子不歸零），再到場上收走新蘋果，確認 VR 和網頁都加 1。無頭顯預覽不能替代這一項。

## 目前做了什麼、還沒做什麼

現在可以買道具、放進物品欄、選取後發射，並對 NPC 造成傷害；也可以由 Unity 切進瘋狂模式，改用每發付費的連發槍。

寶貝球、弓箭、狙擊槍子彈與炸彈有各自的模型。炸彈第一次碰撞就爆炸，會顯示橘色粒子與範圍，預設半徑 **3 Unity 單位**；範圍外或被實體障礙擋住的目標不受傷。可在 `BombProjectile` 的 **Blast Radius** 調整。寶貝球還不能捕捉，狙擊槍不是射線。

VR 也會看到這些道具和瘋狂模式子彈飛過場景。可用無頭顯 VR 客戶端站在 CCTV 光錐側邊，網頁獵人往它前方射：兩邊會看到模型，撞地或撞牆後模型消失。只有主機算碰撞和傷害；主機和 VR 客戶端要一起更新。

`Assets/_Project/Scenes/_flow test/MainGame.unity` 現在也已在 `ServerOnly` 下放入三個管理器，並將 ShopManager、ItemUseManager 和 CCTV View Switcher 的五個引用接到場景物件。場景中的 FruitManager 也已接到 CCTV View Switcher，收滿場景設定的水果時可呼叫 `EnterCrazyMode()`。`NetworkSceneSettings` 原本就指向此場景，正常 flow 不必再切到 Haohao 測試場景。`_flow test` 的商品測試價格與 Haohao 場景相同：10,000／10,000／59,900／59,900。

`_flow test` 開局仍是 **3 顆**。追加蘋果後請以 HUD 的收集數字為準；原有圖示最多顯示三顆。手機的背景音樂預設關閉，在直播頁按「播放背景音樂」並調整音量；它不影響音效，離房停止播放。實體手機和 Safari 尚未驗收。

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

# 觀眾網頁：Photon signaling + GitHub Pages

觀眾用手機掃 QR code 開網頁觀看 CCTV，不需要自己架 signaling server。

```
建立連線：  瀏覽器 ──offer / ICE──► Photon Realtime 房間 ──► Unity 主機（回 answer / ICE）
            兩邊 ──「我的公開 IP？」──► stun.l.google.com
連上之後：  Unity 主機 ════ 影像 + data channel ════► 瀏覽器（P2P）
```

尚未設定 TURN，所以對稱型 NAT 的網路可能連不上，例如部分 4G/5G 或校園網路。

## 程式位置

| 部分 | 檔案 |
|---|---|
| Unity signaling | `Assets/_Project/Scripts/Streaming/PhotonSignaling.cs`（`ISignaling` 實作，獨立 asmdef `LiveStock.Streaming`） |
| Unity 設定 | `PhotonSignalingSettings`，已套用在 `Assets/_Project/Settings/LiveStockRenderStreamingSettings.asset` |
| 連結與金鑰 | `Assets/_Project/Scripts/Streaming/ViewerLinks.cs`（產生金鑰、組連結、印出並存成 `viewer-links.txt`） |
| 啟動 bat | `Assets/_Project/Editor/LiveStockBuild.cs` 的 `ServerBatTemplate`（Editor 選單 `LiveStock > Build > 3. Create Start-Server.bat`） |
| 房名 | `ServerOnly` 啟動串流前，把 Fusion session 名稱設為 signaling 房名 |
| 網頁 signaling | `WebApp/client/src/photonsignaling.js` |
| 網頁設定 | `WebApp/client/public/js/site-config.js` |
| Photon JS SDK | `WebApp/client/src/vendor/photon-realtime.js`（npm `photon-realtime@4.4.0` 的瀏覽器版） |
| 部署 | `.github/workflows/pages.yml`（push 到 main 且改到 `WebApp/client/**` 時發佈） |

## 一次性設定

1. 到 Photon Dashboard 建一個新 App，類型選 **Realtime**（不是 Fusion），並複製 App Id。
2. 在 Unity 選取 `LiveStockRenderStreamingSettings` asset，在 Signaling Settings 填入：
   - App Id：剛才的 Realtime App Id
   - Region：`asia`
   - App Version：`livestock-signaling-1`
   - Room Name：留空，表示跟隨 Fusion session 名稱（預設 `LIVESTOCK-DEV`）
   - Viewer Url：`https://<帳號>.github.io/<repo>/`（結尾要有 `/`）。也可以不填，改在 `Start-Server.bat` 設定 `VIEWERURL`，見下方「啟動 server 與顯示連結」
3. 在 `WebApp/client/public/js/site-config.js` 填入同一個 `appId`。`region`、`appVersion` 必須和 Unity 相同。
4. 到 GitHub repo → Settings → Pages → Source 選 **GitHub Actions**。私人 repo 需要付費方案才能用 Pages。
5. 把以上變更 push 到 main，Actions 會自動部署。

## 兩種連結

| 對象 | 網址 | 頁面上的按鈕 |
|---|---|---|
| 觀眾（QR code） | `https://<帳號>.github.io/<repo>/?room=<房名>` | 只有「當觀眾」 |
| 獵殺方（私下傳） | `https://<帳號>.github.io/<repo>/?room=<房名>&key=<獵人金鑰>` | 只有「加入玩家」 |

- 沒有帶 `?room=` 時，會使用 `site-config.js` 的 `defaultRoom`（`LIVESTOCK-DEV`）。
- 觀眾網址不含金鑰，所以房名固定時，QR code 可以先印好重複使用。
- 獵人金鑰由 Unity 驗證（`CCTVViewSwitcher.AdmitToRoom`），網頁只負責隱藏按鈕。金鑰錯誤時，網頁會顯示「獵殺方連結無效或已過期」。
- 金鑰來源是 `CCTVViewSwitcher` 的 **Hunter Key** 欄位：
  - 留空：每次啟動伺服器時隨機產生 8 碼，同一次執行期間不會變。
  - 填入固定值：每次都用同一組金鑰，連結可以重複使用。
- 金鑰也可以用命令列 `-hunterKey` 指定，優先順序是：命令列 > Inspector 的 Hunter Key > 隨機產生。

## 啟動 server 與顯示連結

`Start-Server.bat` 的行為：

- 啟動 Unity server，並把完整 log 寫到同資料夾的 `server.log`（上一次的 log 移到 `server.prev.log`）。
- bat 視窗**保持開啟**，即時顯示 `server.log` 裡和連線有關的行：`ViewerLinks`、`PhotonSignaling`、`Signaling:`、`ServerConnectionManager`、`ServerOnly`、`Exception`。XR 診斷等雜訊會被濾掉。
- 關掉 bat 視窗不會關掉 server，Unity 是獨立啟動的。
- 因為 log 改寫到 `server.log`，原本的 `Player.log` 不會再更新。

bat 開頭有兩個設定，填了就不需要為了換網址或金鑰重新 build：

```
set VIEWERURL=https://<帳號>.github.io/<repo>/
set HUNTERKEY=FARM2026
```

- `VIEWERURL` 會以 `-viewerUrl` 傳給 Unity，`HUNTERKEY` 以 `-hunterKey` 傳入。留空就不傳。
- `HUNTERKEY` 留空時，每次啟動會隨機產生新金鑰。

連結出現的時機與位置：

- **要等遊戲進到 MainGame 才會出現**，大廳階段 signaling 還沒啟動，觀眾此時會看到「找不到房間」。
- 連上 Photon 後，會在 Console 和 `server.log` 印出（`[ViewerLinks]` 開頭）：
  - `觀眾網址（做成 QR code）`
  - `獵殺方專屬連結（只傳給獵人）`
- 同時寫入 exe 旁的 `viewer-links.txt`，之後可以直接開檔複製。
- 沒設定 Viewer Url 時，連結開頭會顯示 `<Viewer Url>`，把它換成你的 Pages 網址即可，房名和金鑰仍然正確。
- 這些印出和 `viewer-links.txt`、`-viewerUrl`、`-hunterKey` 是較晚加入的功能，**需要用新版程式 build** 才有；舊的 build 只有 `Joined Photon room ...` 這類訊息。bat 本身可以搭配舊 build 使用。

## 注意事項

- 每位觀眾在觀看期間都會留在 Photon 房間，所以每人佔 1 CCU。免費方案上限是 20 CCU，人數更多要升級方案。
- 同一個房名只能有一台 Unity 主機。
- 本機開發時仍可用 Node server（`npm start`）提供網頁，signaling 一樣走 Photon。想改回 WebSocket server，把兩邊都改回去即可：網頁 `site-config.js` 的 `signaling: 'server'`，Unity 改用 `WebSocketSignalingSettings`。
- 網頁資源要用相對路徑，因為 Pages 的網址有 `/<repo>/` 子路徑。
- 展示用的 Server 電腦**不需要放 WebApp 資料夾，也不用跑 Node**：網頁由 GitHub Pages 提供，signaling 走 Photon，電腦只要能連外網。bat 找不到 `WebApp` 時會自動略過，只啟動 Unity。
- 房名來自 bat 的 `ROOM`（Fusion 房名），signaling 房名跟著它；QR code 的 `?room=` 必須和它一致。正式展示建議換成不好猜的房名。
- App Id 是公開識別碼，放在 `site-config.js` 沒問題，風險是別人佔用 CCU。signaling 請使用獨立的 Realtime App，不要和 Fusion 共用。
- Render Streaming 設定（含 App Id）會被打包進 build，所以 App Id 要在 build 之前填好；Viewer Url 與獵人金鑰改用 bat 設定即可不必重 build。

## 連線測試順序

1. **電腦本機**：啟動 server，進到 MainGame，確認 log 出現 `Joined Photon room '<房名>' as host actor 1`；用電腦瀏覽器開觀眾連結，按「當觀眾」。
2. **手機與電腦同 Wi-Fi**：同網路幾乎一定能直連，失敗代表設定問題。
3. **手機改用 4G/5G**：這一步通了才代表外面的人可以連。若一直沒畫面，就是 NAT 擋住，才需要加 TURN。

常見狀況：

| 畫面顯示 | 原因 |
|---|---|
| 尚未設定 Photon App Id | `site-config.js` 的 `appId` 沒填，或還沒部署到 Pages |
| 找不到房間「…」 | Unity 還沒進 MainGame，或房名不同 |
| 連線逾時 | App Id、`region` 或 `appVersion` 兩邊不一致 |
| 獵殺方連結無效或已過期 | 金鑰不對，或 server 重啟後金鑰已更換（`HUNTERKEY` 留空時每次不同） |
| 加入了但一直沒畫面 | WebRTC 打洞失敗：同 Wi-Fi 通、4G 不通時是 NAT 問題 |

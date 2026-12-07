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
   - Viewer Url：`https://<帳號>.github.io/<repo>/`，Unity 會在 Console 印出含 `?room=` 的完整網址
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
- Unity 連上 Photon 後，Console 會印出兩行網址（需先填 **Viewer Url**）：
  - `觀眾網址（做成 QR code）`
  - `獵殺方專屬連結（只傳給獵人）`

## 注意事項

- 每位觀眾在觀看期間都會留在 Photon 房間，所以每人佔 1 CCU。免費方案上限是 20 CCU，人數更多要升級方案。
- 同一個房名只能有一台 Unity 主機。
- 本機開發時仍可用 Node server（`npm start`）提供網頁，signaling 一樣走 Photon。想改回 WebSocket server，把兩邊都改回去即可：網頁 `site-config.js` 的 `signaling: 'server'`，Unity 改用 `WebSocketSignalingSettings`。
- 網頁資源要用相對路徑，因為 Pages 的網址有 `/<repo>/` 子路徑。

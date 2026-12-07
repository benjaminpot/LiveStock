# LiveStock 建置與啟動

本文件說明如何建置 Quest VR Client 與 Windows Server,以及如何啟動整套遊戲。

## 架構

| 角色 | 平台 | 起始場景 | 如何區分 |
|---|---|---|---|
| VR Client | Meta Quest(Android APK) | `Menu_VRClient` | 一般啟動 |
| Server | Windows(exe) | `ServerBootstrap` | 啟動參數 `-flow-server` |
| WebApp(網頁獵人／CCTV) | 瀏覽器 | — | `WebApp/`(Node) |

兩個 build 使用**同一份** Build Profiles 場景清單。Fusion 用場景 build index 同步,所以場景順序改了以後,Server 與 Client 都要重新 build。

## 一、建置

建置選單在 Unity 的 **`LiveStock > Build`**(程式:`Assets/_Project/Editor/LiveStockBuild.cs`)。

| 選單 | 輸出 |
|---|---|
| Quest Client (APK) | `Builds/Quest/LiveStock.apk` |
| Quest Client (APK, Development) | 同上,可連 Profiler,有 Development 浮水印 |
| Windows Server | `Builds/Server/LiveStockServer.exe` 和 `Start-Server.bat` |
| Windows Server (Development) | 同上,Development 版 |
| Fix Quest XR Settings Only | 只修 Android XR 設定,不 build |

注意事項:

- **平台切換**:目前平台不對時,第一次點選單只會切換平台。等匯入完成後,再點一次同一個選單才會 build。
- **Quest 自動設定**:Quest build 會自動處理以下設定。
  - 啟用 Android 的 OpenXR loader 與 Meta Quest Support。
  - 範本預設的 Package Name 改成 `com.livestock.game`。
  - 使用 IL2CPP 加 ARM64,輸出 `.apk`。
- **PeerMode**:build 時 Fusion PeerMode 暫時切成 Single,build 完還原。
- **場景存檔**:未存檔的場景會先詢問是否儲存。

## 二、安裝到 Quest(MQDH)

1. Quest 需先開啟開發者模式。用 USB-C 連接電腦,頭盔內選擇「一律允許 USB 偵錯」。
2. 開啟 Meta Quest Developer Hub,在 Device Manager 確認看得到頭盔。
3. 把 `Builds/Quest/LiveStock.apk` 拖進 MQDH 安裝。
4. 在頭盔裡開 **Library**,篩選器選 **Unknown Sources**,開啟 LiveStock。

如果因簽章不同而安裝失敗,先在 MQDH 解除安裝舊版,或執行:

```powershell
adb uninstall com.livestock.game
```

## 三、啟動 Server

雙擊 `Builds/Server/Start-Server.bat`,它會:

1. 如果在 `..\..\WebApp` 找到 WebApp,另開一個視窗執行 `npm run build && npm start`。
2. 用 `-flow-server -room <ROOM> -region <REGION>` 開啟 `LiveStockServer.exe`,視窗模式 1280×720。

Server 畫面顯示 `Lobby open. Waiting for players.` 後,VR Client 就能連線。

**不要直接雙擊 `LiveStockServer.exe`**:沒有 `-flow-server` 參數時,它會變成一般 Client。

### 更改房間名稱與區域

用記事本編輯 `Start-Server.bat` 開頭兩行:

```bat
set ROOM=LIVESTOCK-DEV
set REGION=asia
```

- `REGION` 使用 Photon 區域代碼,例如 `asia`、`jp`、`kr`、`eu`、`us`。
- 也可以手動執行:

```powershell
.\LiveStockServer.exe -flow-server -room MYROOM -region asia
```

- 沒帶 `-room` 或 `-region` 時,使用 `ServerBootstrap` 場景裡 `ServerConnectionManager` 的設定值(預設 `LIVESTOCK-DEV`、`asia`)。
- 重新 build Server 會覆寫 `Start-Server.bat`,原本在 bat 裡改的房名會被蓋掉。想長期改預設值,請改 `LiveStockBuild.cs` 或場景裡的設定。

### 讓其他端進同一間房

| 端 | 怎麼設定 |
|---|---|
| VR Client | 在選單的房間／區域輸入框填一樣的值;沒有輸入框時,改 `Menu_VRClient` 裡 `ConnectionManager` 的 `defaultRoomName`／`defaultRegion`,再重新 build APK |
| 網頁 | 網址加 `?room=<ROOM>`,或改 `WebApp/client/public/js/site-config.js` 的 `defaultRoom` |

網頁的影像信令房間會自動跟隨 Server 實際的房間名稱。

## 四、WebApp

- 目前 `site-config.js` 的 `signaling` 是 `'photon'`,信令走 Photon 雲端。
  - 網頁已部署在靜態主機(例如 GitHub Pages)時,不必啟動本機 WebApp。
  - 改成 `'server'` 時,一定要啟動本機 WebApp。
- 本機 WebApp 需要 Node.js,且已在 `WebApp/` 執行過 `npm install`。預設使用 port 80。
- 單獨啟動 WebApp:執行 `WebApp/run.bat`。
- Server 資料夾複製到別台電腦時,`Start-Server.bat` 找不到 WebApp,只會啟動 Unity Server。

## 五、完整啟動順序

1. 雙擊 `Start-Server.bat`,等 Server 顯示 Lobby open。WebApp 視窗也會一起開。
2. VR 玩家戴上 Quest,開啟 LiveStock,用相同房名與區域連線。
3. 網頁玩家開啟網頁(必要時加上 `?room=`)。
4. 在 Server 畫面按 Load Map,再按 Start Game。

## 除錯

| 狀況 | 檢查 |
|---|---|
| Quest 進不了 VR、黑畫面 | 執行 `LiveStock > Build > Fix Quest XR Settings Only`,確認 `Project Settings > XR Plug-in Management > Android` 的 OpenXR 有勾 |
| Client 連不上 | 房名或區域不一致;Server 未顯示 Lobby open;網路擋 Photon |
| 看 Quest log | MQDH 的 Logcat,或 `adb logcat -s Unity` |
| 看 Server log | `%USERPROFILE%\AppData\LocalLow\<公司名>\LiveStock\Player.log` |
| WebApp 無法啟動 | port 80 被占用;未安裝 Node.js;未執行 `npm install` |

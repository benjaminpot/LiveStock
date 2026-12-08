# LiveStock 建置與啟動

本文件說明如何建置 Quest VR Client 與 Windows Server,以及如何啟動整套遊戲。

## 架構

| 角色 | 平台 | 起始場景 | 如何區分 |
|---|---|---|---|
| VR Client | Meta Quest(Android APK) | `Menu_VRClient` | 一般啟動 |
| Server | Windows(exe) | `ServerBootstrap` | 啟動參數 `-flow-server` |
| WebApp(網頁獵人／CCTV) | 瀏覽器 | — | `WebApp/`(Node) |

兩個 build 使用**同一份** Build Profiles 場景清單。Fusion 用場景 build index 同步,所以場景順序改了以後,Server 與 Client 都要重新 build。

## 一、建置(用 Build Profiles)

用 Unity 的 **File > Build Profiles** 來 build。`LiveStock > Build` 選單(`Assets/_Project/Editor/LiveStockBuild.cs`)只負責在 build 前準備設定,不負責 build。

之所以分開,是因為在同一步驟裡改設定再立刻 build,Unity 會重新編譯,build 就會因 `scripts are compiling` 失敗。

### Quest Client

1. 執行 `LiveStock > Build > 1. Prepare Quest Client Settings`,它會處理:
   - 啟用 Android 的 OpenXR loader 與 Meta Quest Support。
   - Package Name 改成 `com.livestock.game`(只在還是範本預設值時才改)。
   - 使用 IL2CPP 加 ARM64,輸出 `.apk` 而不是 `.aab`。
   - Fusion Peer Mode 設成 **Single**。
2. 等 Unity 右下角的編譯／匯入轉圈結束。
3. 開 **File > Build Profiles**,選 **Android**。如果還不是目前平台,按 **Switch Platform**,等匯入完成。
4. 確認 Scene List 是共用清單:Menu_VRClient、ServerBootstrap、Lobby、MainGame,順序不能動。
5. 按 **Build**,輸出到例如 `Builds/Quest/LiveStock.apk`。

### Windows Server

1. 執行 `LiveStock > Build > 2. Prepare Windows Server Settings`,把 Peer Mode 設成 Single。
2. 開 **File > Build Profiles**,選 **Windows**,按 **Switch Platform**,等匯入完成。
3. 按 **Build**,選一個**空資料夾**,例如 `Builds/Server/`。
4. Build 完成後執行 `LiveStock > Build > 3. Create Start-Server.bat...`,選剛剛的輸出資料夾。它會在資料夾裡產生 `Start-Server.bat`。

### 注意

- **Peer Mode**:Single 是給實機與 build 用的。之後要在 Editor 裡用多個測試玩家,要切回 `GDC_METAVERSE > Peer Mode > Multiple`。
- **改設定不必重做**:Prepare 只需要在設定被改掉後再執行一次。平常可以直接到 Build Profiles 按 Build。
- **Development Build**:要接 Profiler 或看詳細 log 時,在 Build Profiles 勾 Development Build。
- **只修 XR**:`LiveStock > Build > Fix Quest XR Settings Only` 只修 Android XR 設定。

## 二、安裝到 Quest(MQDH)

1. Quest 需先開啟開發者模式。用 USB-C 連接電腦,頭盔內選擇「一律允許 USB 偵錯」。
2. 開啟 Meta Quest Developer Hub,在 Device Manager 確認看得到頭盔。
3. 把 build 出來的 `.apk` 拖進 MQDH 安裝。
4. 在頭盔裡開 **Library**,篩選器選 **Unknown Sources**,開啟 LiveStock。

如果因簽章不同而安裝失敗,先在 MQDH 解除安裝舊版,或執行:

```powershell
adb uninstall com.livestock.game
```

## 三、啟動 Server

雙擊 Server 資料夾裡的 `Start-Server.bat`,它會:

1. 如果 `WEBAPP` 路徑找得到 WebApp,另開一個視窗執行 `npm run build && npm start`。產生 bat 時會自動填入專案 `WebApp` 的相對路徑。
2. 用 `-flow-server -room <ROOM> -region <REGION>` 開啟 server 的 exe,視窗模式 1280×720。

Server 畫面顯示 `Lobby open. Waiting for players.` 後,VR Client 就能連線。

**不要直接雙擊 server 的 exe**:沒有 `-flow-server` 參數時,它會變成一般 Client。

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
- 重新 build 不會動到 `Start-Server.bat`。但重新執行「3. Create Start-Server.bat」會把它覆寫回預設值。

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
- Server 資料夾複製到別台電腦時,改 bat 裡的 `WEBAPP` 路徑;找不到 WebApp 時只會啟動 Unity Server。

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

# 低頭吃蘋果、假蘋果、附近真蘋果與大門指示器

更新日期：2026-12-06

## 行為

- **吃蘋果**：身體進入蘋果原本的 proximity trigger，且頭盔往下超過 30°，Server 才開始累積進度。連續 3 秒吃完；中斷後進度在 3 秒內慢慢流失到 0。兩人同時吃同一顆時，由先被 Server 判定的人得到。扳機或滑鼠點擊已不會收集蘋果。
- **進度條**：在蘋果上方，只在 Client 顯示；Server 不顯示，所以 CCTV 看不到。
- **假蘋果**：每局由 Server 隨機挑選，結果只存在 Server，不會同步出去。吃完後，VR Client 看到大便，Server（CCTV）仍看到原本的蘋果；假蘋果不計入 `CollectedFruitCount`。
- **附近真蘋果**：Server 計算每位玩家身體中心水平 2 m 內「未被吃、非假的」蘋果數，透過 `NetworkWorld.NearbyRealAppleCountFor(player)` 同步，顯示在 Player_UI 狀態文字的第二行。
- **大門指示器**：`NetworkWorld.EscapeGatesOpen` 為 true 後，玩家視線前下方會出現指向最近 `EscapeGateMarker` 的箭頭與距離；距離小於 2 m 時隱藏。Server 不建立箭頭。

## 可調參數

| 位置 | 欄位 | 預設 |
| --- | --- | --- |
| `NetworkApple.prefab` › `FruitPickup` | `eatSeconds` / `drainSeconds` / `headDownAngle` | 3 / 3 / 30° |
| 地圖的 `MapNetworkSetup` | `fakeAppleCount`（至少保留 RequiredFruitCount 顆真蘋果） | 0 |
| ServerBootstrap/Lobby 的 `NetworkWorld` | `nearbyAppleRadius` | 2 m |
| 場景的 `EscapeGateGuide` | `forwardDistance` / `heightOffset` / `arriveDistance` | 0.9 / -0.35 / 2 m |
| 桌面 Client 的 `NetworkInputSource` | `desktopEatPitch`（按住 F 時送出的低頭角度） | 60° |

## 接到 MainGame（之後由你手動放）

1. 在 MainGame 建一個空物件，加上 `EscapeGateGuide`，`arrowPrefab` 指定 `Assets/_Project/Prefabs/UI/EscapeGateArrow.prefab`。
2. 在每座逃生門的位置放空物件並加上 `EscapeGateMarker`（Scene 視窗會顯示黃色 Gizmo）。
3. 想要假蘋果時，在 MainGame 的 `MapNetworkSetup` 增加蘋果並設定 `fakeAppleCount`。
4. 瘋狂模式流程在 Server 端呼叫 `NetworkWorld.For(runner).OpenEscapeGatesAsServer()`。測試時也可以在 Play Mode 對 Server 的 NetworkWorld 用右鍵選單「測試/開啟逃生門指示」。

## 測試

- 測試場景：`Assets/_Project/Scenes/_flow test/AppleFeature_Test.unity`（MainGame 的複本，8 顆蘋果中 3 顆是假的，4 座 EscapeGate 位置各有標記點）。不在 Build Settings 內。
- 桌面 Client：按住 **F** 代替低頭。
- 手動測試（選單 `LiveStock > Apple Features`）：
  1. Play Mode 停止時點 **Use Test Scene (AppleFeature_Test)**：暫時把 `NetworkSceneSettings.MainGameScene` 指向測試場景，並在 Build Settings 勾選它。
  2. 照平常的 Connection Test 流程開 Server 與 Client。開局至少要一名 VR 玩家，可用 **Open VR Client Menu (no headset)**。
  3. Server 按 Load MainGame → Start Game。
  4. VR 預覽端低頭：Play Mode 中把 `CenterEyeAnchor` 的 Rotation X 設成 60。
  5. 測大門箭頭：點 **Open Escape Gates (Server)**。
  6. 結束後點 **Restore MainGame**，再 commit 或建置。
- 自動驗收（Editor 已開啟、Play Mode 停止時）：

```powershell
unity command run_script --caller plugin --skill unity-cli -- --file Tools/AppleFeatures/AppleFeatureAcceptance.cs --entry AppleFeatureAcceptance.Prepare --args '[]'
unity command menu --caller plugin --skill unity-cli -- --path "LiveStock/Connection Test/Open VR Client Menu (no headset)"
unity command run_script --caller plugin --skill unity-cli --timeout 900 -- --file Tools/AppleFeatures/AppleFeatureAcceptance.cs --entry AppleFeatureAcceptance.Run --args '[]' --timeout_ms 800000
unity command menu --caller plugin --skill unity-cli -- --path "LiveStock/Connection Test/End Test"
unity command run_script --caller plugin --skill unity-cli -- --file Tools/AppleFeatures/AppleFeatureAcceptance.cs --entry AppleFeatureAcceptance.Restore --args '[]'
```

  Prepare 會暫時把 `NetworkSceneSettings.MainGameScene` 指向測試場景，Restore 還原。結果寫在 `.tmp/AppleFeatureAcceptance.json`。
- 資產設定腳本：`Tools/AppleFeatures/ConfigureAppleFeatures.cs`，可重複執行，不會開啟或修改 MainGame。

## 尚未驗證／已知限制

- 未在實體 Quest 驗證低頭判定的角度與手感；Editor 驗收用的是無頭盔 VR 預覽，以旋轉 HeadAnchor 模擬低頭。
- 大便模型是 `Assets/_Project/model/poop.obj`：由 `poop.glb` 轉換而來（專案沒有 glTF 匯入套件，本機也沒有 Blender，所以沒輸出 FBX），已套用節點變換，材質換成 URP 的 `PoopBody`／`PoopWhite`／`PoopBlack`。大便的眼睛朝世界 +Z 方向，不會轉向玩家。
- `NetworkWorld`、`FruitPickup` 新增了 Networked 欄位，Server 與所有 Client 必須使用同版本建置。
- `Tools/ConnectionFlow/FruitGameplayAcceptance.cs` 本來就引用已不存在的 API（例如 `HasClearRay`），也還是舊的點擊收集流程，這次沒有更新。

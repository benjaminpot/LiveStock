# 蘋果技能池與 HUD

2026-12-09。實作位於 VR-skill-v2，基準 commit fa51a8566cd1196d32d4e932e7e5226acbab8eb4。
已完成程式與序列化設定修改及靜態檢查；未主動編譯、測試、Build 或進入 Play Mode，實際玩法仍待人工驗證。

## 規則

Server 在玩家成功吃完真蘋果後，給實際進食的 VR 玩家抽一次技能。假蘋果不抽，全隊任務也只計真蘋果。同顆蘋果沿用已收集狀態避免重複結算。技能池初始護盾／衝刺各 50%，各最多儲存 3 次；已滿技能排除後重新按其餘權重抽，全部滿額時只結算蘋果。0 權重不抽；沒有正權重候選時發出一次設定警告、不發技能，任務仍正常進行。

左手 X 在主動衝刺未生效且有庫存時扣 1 次，生效中重按不扣也不延長。受擊時護盾自動扣 1 層，給短暫無敵與逃生加速；無敵期命中不扣護盾且不淘汰。兩種加速重疊取較高倍率。效果中取得庫存不刷新 Server 計時。

回合結束、淘汰及場景重置清理 Server 庫存與計時；Client 在回合外、淘汰、停用時清理倒數與速度。斷線依原有玩家生命週期移除，不提供跨 session 庫存保存。

## 2026-12-10：技能 HUD 改為身體跟隨 World Space

使用者已確認技能 UI 跟隨角色身體。正式 VR 與無頭顯 Preview 都使用獨立 World Space Canvas；依 VRClientPoseSource.RigRoot 的位置與水平 yaw 定位，不依 tracked head 的旋轉或位置定位。這是角色 locomotion 根節點，不是新增胸部追蹤器。盾牌破裂的畫面邊緣 glow 與技能圖示分離，仍沿用原有 VR 視野提示。

本次基準 commit f7f412fa0aecfd8cbc2145b881a5fd2934dd7e2c，修改前檔案備份位於原機 `/private/tmp/livestock-body-hud-baseline-20261210`。只做靜態檢查，未主動編譯／執行遊戲。

## 元件、參照及可調參數

- `Assets/_Project/Prefabs/Multiplayer/LobbySessionState.prefab` 的根 `/LobbySessionState` 已有 `NetworkWorld`，不需要新掛元件。`Apple skill pool (Server)`：`Shield Draw Weight=1`、`Sprint Draw Weight=1`、`Max Shield Charges=3`、`Max Sprint Charges=3`。機率欄位為 Edit Mode 換算結果，請調權重。例如 2:3 為 40%:60%。
- 同元件 `Apple Buff Rules` 沿用主動衝刺 3 秒／1.8 倍、無敵 3 秒、逃生加速 2 秒／2 倍；有效設定仍可由現有 server_config.yml 的 buff 段覆寫，套用時機沿用專案原流程。新抽取權重及上限使用 Prefab Inspector。
- `Assets/_Project/Scenes/_flow test/Menu_VRClient.unity` 的 `/ConnectionManager` 已有 `PlayerGameplay`。`Thunder Icon` 指向 `Assets/_Project/Art/UI/AbilityIcons/Thunder.png`；`Shield Icon` 指向同資料夾 `shield.png`，單張 Sprite fileID 均為 21300000。
- `PlayerGameplay / Apple Ability HUD`：黃／藍色背景可調 `Sprint Hud Color`、`Shield Hud Color`；圖示大小 64、間距 16；`Charge Badge Size=22`、`Charge Badge Offset=(0,0)`；VR 與 Preview 共用身體相對位置設定，已移除螢幕像素的 Preview Ability Hud Offset。
- `PlayerGameplay / Body-following world-space HUD`：`Ability Body Anchor` 在 Menu_VRClient 指向現有 VRClientPoseSource 的 Rig Root（序列化 fileID 1681867941）；未指定時只從本機既有 VRClientPoseSource.RigRoot 或 LocalVRRig 取得。`Ability Hud Body Offset=(-0.45,1.4,1.5)`，依序為左右／離根節點高度／前後，單位公尺；`Ability Hud Body Rotation=(0,0,0)` 為相對身體水平朝向的額外旋轉。HUD Scale 仍為 0.1，Canvas 基礎 scale 0.03，維持先前約 0.192 公尺的單格尺寸。數量 0 為低透明度，得到技能恢復亮度；倒數與 EMPTY 文字位於圖示下方。`Ability Hud Viewing Distance` 目前只控制獨立的護盾邊緣 glow，不控制技能圖示。
- `Assets/_Project/Prefabs/Multiplayer/NetworkVRSheep.prefab` 根 `/NetworkVRSheep` 已有 `VRNetworkAvatar`。擁有者 RPC 現在傳送整數庫存，並用每 avatar 序號忽略重複／舊通知；收到狀態時扣除傳輸耗時後更新剩餘時間。
- Server 管理面板會顯示實際護盾／衝刺庫存。沒有新增 Manager、Script 資產或需要手動掛載的元件。

## 執行時產生的 UI

正式 VR 與無頭顯 VR Preview 都在 `/ConnectionManager/AbilityWorldCanvas/AbilityHUD/AbilitySlot1..3` 產生技能 UI。Canvas 使用 World Space，掛在啟用中的本機 ConnectionManager 下；LateUpdate 更新位置與朝向為角色根節點位置加身體偏移、根節點的水平 yaw 加額外旋轉，不讀頭部方向來定位技能圖示。

AbilitySlot1 是閃電、AbilitySlot2 是護盾、AbilitySlot3 是逃生加速。各 Slot 的 Background、Countdown、CountdownCenter、Icon 依序繪製；前兩格有 ChargeBadge/Count。僅在進行中回合、目前選中且未淘汰／未顯示結算的 Client 顯示。Preview 不提供鍵盤技能輸入或模擬獎勵；Desktop 仍不顯示技能 HUD、不授予技能。

## 靜態檢查

檢查了進食的兩個入口、個人庫存寫入、擁有者 RPC 發送／接收、X 及護盾資格、效果與回合重置、生成 UI 的圖層／繪製順序、Sprite GUID 和 Scene／Prefab 欄位。搜尋確認舊技能 bool 引用及固定第一／第二顆解鎖程式已移除。git diff --check 無空白錯誤。

尚未驗證 Unity 編譯、Fusion RPC weaving、VR 視野／UI 遮擋、手把輸入、網路延遲與多人獎勵歸屬。Server 與所有 Client 必須使用更新後相同的 RPC 版本；舊打包版本不能驗證本次修改。

## 人工測試

1. 由使用者開啟 Connection Test 的 Server 與 VR Client，載入 MainGame、開始回合。正式 VR 應看見黃圈黑閃電、藍圈黑護盾及兩個 0。無頭顯 Preview 只檢查同樣 UI；F2 切換後只有目前選中 Client 的預覽 HUD 可見。
2. 正式 VR 吃真蘋果，每顆只讓本人一項庫存加 1；另一位玩家不變。吃假蘋果不得增加技能或全隊真蘋果數。
3. 各種最多 3 次；一種滿額時只抽另一項（若其權重為正），全部滿額仍能完成蘋果任務。可暫在 Prefab 調單項權重以方便人工覆蓋技能，完成後還原；先確認自己的未儲存改動。
4. 有衝刺次數按左手 X，扣 1 並加速／倒數；持續期間再按不扣。效果結束速度恢復，剩餘庫存仍可再使用。
5. 有護盾時讓攻擊命中，扣 1、無敵與逃生加速；無敵期間連續命中不扣。無敵後再次命中才消耗下一層；無護盾又不無敵才依既有規則淘汰。
6. 加速期間吃蘋果可補未滿庫存，既有效果不重新計時；兩種加速重疊及各自到期都正確恢復。
7. 結算、回 Lobby、重開，確認庫存歸零、HUD 倒數／訊息消失、速度恢復；不同玩家、重連各自確認狀態。

## 復原基準

修改前涉及的來源檔案與 Scene／Prefab，以及舊計畫，另存於 `/private/tmp/livestock-ability-baseline-20261209`。這是已儲存檔案備份，不是經過遊戲測試的基準，亦不是 Git commit。原有 XR Settings、暫存／未追蹤美術和先前圖示接線都保留；本次沒有 stage、commit 或切換分支。

## 身體跟隨 UI 的人工驗證

1. 使用者開始 VR 回合：技能圖示應位於角色前方 1.5 公尺、偏左 0.45 公尺、離角色根節點高 1.4 公尺附近。
2. 身體根節點不動、只轉頭／抬頭：圖示應留在原世界位置，不黏住視線。
3. 透過既有 locomotion 移動或轉向角色根節點：圖示應跟著身體平移與水平轉向。
4. 無頭顯 Preview 應看見相同世界 UI，F2 切換後只有選中的 peer 顯示；World Space UI 可以被場景幾何遮擋，需由使用者實際檢查位置。
5. 庫存、倒數、X 使用與護盾受擊沿用原流程；結算／離開後 UI 隱藏，動態 Canvas 隨擁有者銷毀。

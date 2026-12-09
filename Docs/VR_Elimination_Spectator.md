# VR 淘汰與觀戰

`_flow test/Menu_VRClient` 的 `ConnectionManager` 持有本機 VR Rig、`PlayerGameplay` 和 `VRSpectatorController`。命中判定仍由主機的 `ItemProjectile → NetworkWorld.TryEliminateVRPlayer` 處理；主機移除被淘汰玩家的網路羊並同步 `AliveVRPlayerCount`。淘汰 RPC 只送死亡提示給被射殺者；如果那是最後一位存活玩家，則直接進入結算畫面。

死亡當下，玩家停留在原位置；頭盔前方顯示半透明黑色遮罩、`YOU DIED` 和「A 進入觀戰模式」。本機移動、選點與互動元件停用，網路姿態輸入停止。按右手 A 一次後，遮罩消失，觀戰鏡頭對齊另一位存活玩家同步的 `CenterEyeAnchor` 位置與完整轉向；羊模型的 `HeadTarget` 仍只供 IK。左手 X 切上一位，右手 A 切下一位。觀戰者本機的羊、手與控制器視覺隱藏，目標羊的模型只在觀戰者本機隱藏以避免遮住鏡頭。重設淘汰狀態時恢復原本啟用的輸入與視覺元件。

`Start Game` 由主機開始 3:00 倒數，至少須有一位已載入地圖的 VR 玩家。倒數到零或最後一位 VR 玩家遭射殺、斷線，主機只結算一次獵殺方勝利，並停止角色輸入、收集與射擊。所有仍在線的 VR 玩家看到 `YOU LOSE` 結算遮罩，可按 A 返回選單；最後一位被射殺者直接看到結算，不必先進入觀戰。獵殺方網頁看到「獵殺方獲勝」，網頁觀眾看到中立的「本局結束：獵殺方獲勝」，皆可按按鈕離開房間。倒數顯示於 VR 與網頁狀態欄。

VR 玩家進入 Lobby 或 MainGame 時，依 Fusion 玩家編號在同一個 `VRSpawnPoint` 右側間隔 2.5 公尺出生；本機 Rig 與主機網路羊使用同一位置，避免多位玩家模型重疊。Server 面板同時顯示連線數、已載入數、實際 Avatar 數與存活 VR 數，供雙人測試區分連線成功與角色生成成功。

VR Preview 可用鍵盤 `A` 進入／切下一位、`X` 切上一位，方便在沒有頭盔的 Mac 上檢查狀態與文字。頭盔雙眼遮罩、鏡頭對齊與快速轉頭舒適度仍須用實機驗證。

## 雙 VR 怎麼測淘汰公告

1. 開 Server，讓兩個 VR 客戶端先連上同一個房間，再按 **Load MainGame → Start Game**。看到 `VR alive: 2` 才開始測。本機 Unity 的選單只會開一個 VR Preview；第二位可以用另一台裝置或另一個客戶端程式。
2. 網頁開兩個分頁，一個加入獵人、一個加入觀眾。獵人買一顆球、從物品欄選取，再對其中一隻 VR 羊射擊。
3. 兩個網頁聊天室都應只出現一則「【系統】VR 玩家 N 被抓了！」。被打中的玩家按 **A** 可觀戰，另一位仍能玩。
4. 淘汰最後一位時，應收到另一則、編號不同的公告，然後進結算。射空、斷線或倒數歸零不應顯示「被抓了」。

## MainGame NPC 結算演出（2026-12-10）

`Assets/_Project/Scenes/_flow test/MainGame.unity` 的 `MapNetworkSetup` 設定 NPC 結算動畫；其他地圖未配置時維持既有行為。`NetworkNpcAuthorityGate` 的 RoundResult partial 實作隨 NPC 元件執行，不需另掛腳本。

- VR 玩家勝利：使用 `Generated/dance2_frames5400_7000.anim` 與專用 `NpcRoundVictory.controller`，原地循環舞蹈，保留頭／前腳 IK。
- 獵殺方勝利：使用 `Generated/Ragdoll/Sheep_Ragdoll_001.anim` 播放一次後保留倒地姿勢，停用 Animator 與 IK。忽略錄檔的絕對根位置，將錄製根旋轉套到 Base_joint；預設 Y 補償 0.3 公尺，對應測試錄製時根節點高於地面的距離。
- 所有 NPC（含當時暫時隱藏待重生者）顯示演出；暫停 AI、NavMesh、一般動作選擇、受擊與重生呈現，停用碰撞。這是結算視覺，不改 NPC Health、存活玩家數或勝負條件。
- 伺服器在既有 EndHuntersWin／EndVRPlayersWin 記錄 RoundEndTick；各 peer 依既有 Phase、Winner 與結束 tick 對齊播放時間。回 Lobby／新地圖重設時間與演出；不傳每幀骨架，也不暫停多人遊戲。
- Inspector：MapNetworkSetup 的 NPC Victory Controller／Clip、NPC Defeat Clip、NPC Result Playback Speed（1）、Loop NPC Victory（開）、NPC Defeat Offset（0, 0.3, 0）。

實作與靜態綁定檢查已完成，未主動編譯、執行 Play Mode 或多人驗證。手動驗收：分別達成 VR 勝利與獵殺方勝利，於 Server/CCTV 確認全部 NPC 原地舞蹈或倒地後保持；結算時原本隱藏的 NPC 應出現並參與演出。回 Lobby 重開 MainGame，確認正常巡邏、受擊閃光／隱藏與重生恢復，並以不同 peer 比對結果。既有 VR 勝利 UI 會遮蔽環境；本次不更改結算 UI 的顯示方式，CCTV／Server 場景仍可觀察 NPC。

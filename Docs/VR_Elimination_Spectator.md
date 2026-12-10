# VR 淘汰與觀戰

`_flow test/Menu_VRClient` 的 `ConnectionManager` 持有本機 VR Rig、`PlayerGameplay` 和 `VRSpectatorController`。命中判定仍由主機的 `ItemProjectile → NetworkWorld.TryEliminateVRPlayer` 處理；主機立即標記玩家淘汰並同步 `AliveVRPlayerCount`；MainGame 配置死亡動畫時，網路羊先播完倒地才 Despawn。淘汰 RPC 只送死亡提示給被射殺者；如果那是最後一位存活玩家，則直接進入整場失敗演出，不先顯示個別死亡 UI。

個別死亡時玩家停留原位置，先播放紅色淡入淡出；約 0.3 秒後，頭盔前方原本的半透明黑色遮罩、`YOU DIED` 和「A 進入觀戰模式」開始淡入。本機移動、選點與互動元件停用，網路姿態輸入停止。按右手 A 一次後，遮罩消失，觀戰鏡頭對齊另一位存活玩家同步的 `CenterEyeAnchor` 位置與完整轉向；羊模型的 `HeadTarget` 仍只供 IK。左手 X 切上一位，右手 A 切下一位。觀戰者本機的羊、手與控制器視覺隱藏，目標羊的模型只在觀戰者本機隱藏以避免遮住鏡頭。重設淘汰狀態時恢復原本啟用的輸入與視覺元件。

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

## 一般死亡倒地與移除（2026-12-10）

MainGame 的 `MapNetworkSetup` 新增「NPC and VR death animation」設定，已引用 `Generated/Ragdoll/Sheep_Ragdoll_001.anim`。兩種角色共用 `SheepDeathPose` 烘焙骨骼播放器，保留各自網路根位置／朝向並停用 Animator、IK 與原本動作來源。此工具由既有 NPC／VR 羊元件呼叫，不需另掛元件。

- **NPC 一般死亡：**伺服器立即將 Health 設為 0、停用 AI／碰撞／NavMesh。DeathStartTick 與計時器複製給各 peer，倒地動畫播完加短暫最後姿勢停留後，才隱藏 Renderer。隱藏之後才等待原本的 respawnDelay，再以同一 NetworkObject 恢復正常行為；不新增 NPC、不改數量或勝負條件。受擊紅色閃光仍只維持 hitFlashDuration，不會整段倒地都變紅。
- **VR 玩家死亡：**伺服器立即淘汰並清除互動／能力／存活判定，停止接受姿勢；avatar 的 IsDying 與 DeathStartTick 讓各 peer 播放倒地。NetworkWorld 另行追蹤待移除 avatar，於動畫結束後由 State Authority Despawn；結算後計時仍會繼續。死亡中的 avatar 不能被重複淘汰或選作觀戰目標。
- **邊界：**斷線、場景切換可提前清除死亡 avatar，避免跨回合殘留。若地圖沒有設定有效動畫／骨架，維持既有移除／隱藏方式，不因缺少動畫卡住。此功能只配置於 `_flow test/MainGame`。
- **原有演出：**NPC 回合結算優先接管一般死亡演出，獵殺方勝利仍保持最後倒地姿勢，VR 勝利仍跳舞。VR 本機死亡／觀戰／結算 UI 照常顯示，頭盔與本機 Rig 不播放骨骼倒地、不上升；自己的網路 avatar 仍依既有規則隱藏，倒地主要由其他玩家與 CCTV 看見。

Inspector 預設：Sheep Death Clip＝Sheep_Ragdoll_001，Sheep Death Playback Speed＝1，Sheep Death End Hold Seconds＝0.1 秒，Sheep Death Offset＝(0, 0.3, 0)。約 6 秒動畫加 0.1 秒停留後隱藏／移除；NPC 再等待既有重生秒數。

完成程式、場景引用及靜態差異檢查；未主動編譯或操作 Play Mode，尚未驗證執行、多人及頭盔效果。手動驗收：

1. 進行中的 MainGame 擊殺 NPC：倒地期間不可再命中／走動，約 6.1 秒才消失，消失後等待既有重生時間，再恢復巡邏與碰撞。連續擊殺及爆炸多目標應各播一次，存活玩家數不受 NPC 死亡影響。
2. 至少兩名 VR 玩家時淘汰其中一名：存活數立即減一，被淘汰者立即進入原本死亡流程；其他玩家及 CCTV 看見網路羊倒地後才消失。觀戰清單不得選到屍體。
3. 淘汰最後一名：勝負立即結算，NPC 維持結算演出；死者的 avatar 在倒地完成後仍會正常移除。護盾擋下的命中不應開始倒地。
4. 倒地中斷線／回 Lobby，確認沒有殘留屍體；重新開局確認正常生成、動作與互動。分別從 Server、至少一個 client 與 CCTV 比對時序；地形起伏處需確認倒地穿地程度並調整 offset。

## Demo 最小版死亡與整場失敗轉場（2026-12-10）

演出由 `Menu_VRClient/ConnectionManager` 上既有的 `VRSpectatorController` 處理，新增 Presentation partial；無新增需掛載的元件、Manager、Shader、素材或套件。原有觀戰操作與伺服器死亡／勝負判定時機不變。

- 個別死亡：沿用 diedClip 播放一次；原生 world-space UI Image 在雙眼共用的 eye anchor 前閃紅，0.3 秒開始顯示原本死亡面板並淡入。右手 A 仍進入原有自由觀戰；不升高、不停止 BGM。
- 獵殺方獲勝：Playing／DeathPrompt／Spectating 直接進入 Result 狀態，立即關閉移動／觀戰傳送、隱藏舊死亡／觀戰面板並停止本機 MainGameBgm。0.4 秒後，本機 VRClientPoseSource.RigRoot 沿世界 Y 平滑升高 1.5 公尺，歷時 2.1 秒；不覆寫追蹤 Camera 的位置或旋轉。1.8 秒開始將原 YOU LOSE 面板以 CanvasGroup 淡入，0.6 秒完成，保留場景背景。演出完成後才接受 A 返回選單。
- 伺服器只增加 HuntersWinByElimination 布林狀態：最後一位經武器命中淘汰時為 true；時間到、斷線與管理員淘汰為 false。個別淘汰 RPC 同時攜帶 lethalHit，避免最後一位等待狀態時先閃出死亡 UI。整場失敗只啟動一次；正在播放的紅色效果沿用，已死亡／觀戰玩家不重播死亡音效，非擊殺結束不新增紅色或死亡音效。
- 沿用現有倒地動畫／延後 Despawn。上升開始後，若自己的既有網路 avatar 還在播放倒地，僅在本機解除其 Renderer 的 forceRenderingOff，以便低頭看見；不建立替身、不延長存活或動畫生命週期。
- MainGameBgm.StopForRoundResult 只停止該 Runner 場景的 BGM；一般／瘋狂曲目仍由既有 MainGameBgm.Update 選擇。新回合任一非 Ended 階段釋放停止旗標，避免略過 Lobby 時卡住。沿用 diedClip，不播放失敗結果音樂；既有勝利音效維持原行為，無新增音訊。
- ResetEliminations、斷線、EndSpectating 與停用元件時，清除紅色效果、UI 透明度及升高狀態，並恢復暫時顯示的自身 avatar。升高只還原本次由演出改動的位置；若場景已把 Rig 移到新出生點，保留新的位置。視覺更新異常時記錄錯誤並顯示原死亡／結果面板，不等待演出。

Inspector 位於 ConnectionManager 的 VRSpectatorController：

| 參數 | 預設 |
| --- | --- |
| Overlay Color | #D00000 |
| Max Overlay Alpha | 0.6 |
| Red Fade In Duration / Hold Duration / Fade Out Duration | 0.1 / 0.2 / 0.5 秒 |
| Rise Start Delay / Height / Duration | 0.4 秒 / 1.5 公尺 / 2.1 秒 |
| Rise Animation Curve | EaseInOut（未設定時用 SmoothStep） |
| Death UI Show Delay / Fade Duration | 0.3 / 0.2 秒 |
| Lose UI Show Delay / Fade Duration | 1.8 / 0.6 秒 |

靜態檢查已完成；未主動編譯、執行測試或操作 Play Mode。此版本新增網路狀態與 RPC 參數，Server／Client 必須使用同一份更新後程式。頭盔雙眼紅色覆蓋、身體／視角時序及暈眩程度仍需使用者實測。現有 Console 曾記錄 Photon DNS 解析失敗（ns.photonengine.io）；這是連線環境的待確認事項，本功能未調整網路設定。

### Demo 手動驗收

1. 至少兩名 VR 玩家：淘汰一位，該玩家只閃紅／播一次既有死亡聲，約 0.3 秒出現死亡 UI；位置不升高、BGM 繼續。按 A 進入原自由觀戰，檢查 X／A 傳送與移動仍可用。
2. 淘汰最後一位：所有 VR 客戶端從各自當前位置升高，X／A 觀戰操作暫停，BGM 停止；不依序跳出 YOU DIED 與 YOU LOSE。約 1.8 秒開始 YOU LOSE 淡入；約 2.5 秒升高完成，場景仍可見。轉頭仍由頭盔控制。
3. 分別在死亡 UI、自由觀戰、仍存活狀態等待倒數歸零／最後玩家斷線：都應升高與顯示 YOU LOSE，但不因非擊殺結束新增閃紅或死亡聲。既有失敗音樂不應播放。
4. 在演出途中斷線／返回 Lobby，再開一局：無紅色殘留、高度不累加、UI 可重用，正常 BGM 能恢復。無頭盔預覽可先用 F2 選中 VR 視角、鍵盤 A／X 檢查流程；不能代替雙眼與舒適度驗收。

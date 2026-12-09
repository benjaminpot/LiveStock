> 2026-12-09 更新：以下為舊版固定解鎖設計的歷史紀錄。現行已確認規則改為每顆真蘋果由本人抽取護盾／衝刺並累積庫存，參閱 [技能池實作與人工驗證](Docs/Apple_Skill_Pool.md)。

# 蘋果 Buff 與 NPC 羊群騷動

希望以個人採果給 VR 玩家直接回報：每人第一顆蘋果解鎖護盾、第二顆解鎖主動衝刺，兩者立即可用；全隊三顆仍觸發瘋狂模式，提升存活及逃脫機會，同時保留混入 NPC 羊群的偽裝玩法。

## In scope

- 以附件的《LiveStock Apple Buff v4 HUD Layout》作為技能與 HUD 規格來源；其中蘋果門檻是全隊三顆。
- 已確認：依每位玩家自己的採果數，第一顆蘋果解鎖護盾，第二顆解鎖主動衝刺。附件原先寫全隊達標後所有存活 VR 玩家解鎖兩種能力，現以使用者確認的個人技能分配為準。
- 已確認：護盾與衝刺在個人採到對應蘋果後立即可用；全隊收集三顆仍獨立觸發瘋狂模式。
- 已確認：主動衝刺是限時速度加成；保留既有 Run/Crouch 輸入，玩家仍自行控制移動方向。
- 技能包括主動衝刺、一次性被動護盾、護盾破裂後短暫無敵及自動逃生衝刺，以及 VR 本機技能 HUD。
- 首版包含玩家技能與 HUD；Panic State 明確延後，日後再接附近 NPC 反應。
- 沿用現有多人權威與蘋果收集流程；護盾破裂保留觸發接點，技能狀態負責端與 HUD 接點仍需依程式確認。

## 現況與證據

- `AnimalNPC` 負責 NPC 生理需求、行為狀態與目的地；`AnimalMotionController` 將行為及 NavMeshAgent 速度轉成 `VRRecordingTargetPlayer` 的錄影動作。
- `NetworkNpcAuthorityGate` 管理網路 NPC 的權威端行為及同步；目前 prefab `NPC_sheep_V6` 同時有這些元件。
- `AnimalMotionController.allowRunMotion` 預設為 false，現有 NPC 狀態沒有 Panic／逃跑狀態。錄影切換腳本已有，但要支援四散逃跑仍需新增狀態與對應動作／速度規則。
- 網路蘋果收集由 `NetworkWorld` 驗證請求，並配合 `FruitPickup` 同步已收集狀態；`FruitManager` 保留離線流程。具體能力解鎖及本機 HUD 接點尚待追查。
- `NetworkWorld.RPC_RequestCollect` 可由 Fusion 的 `RpcInfo.Source` 確認採果者，但現有實作只更新全隊總數，沒有保存每位玩家的採果紀錄；個人採果次數與技能解鎖需要在權威端額外記錄並於回合重設。
- VR 現有移動含 `SheepArmSwingLocomotion`（手臂擺動與速度）及 `VRLocomotionActions`（呼叫 Meta `FirstPersonLocomotor.Run/Crouch`）；prefab 事件已將部分輸入接到 `SetRunning`。新衝刺需疊加／協調這些既有移動狀態，不能假定 NPC 的 `run` 錄影邏輯會控制玩家。
- NPC 動作腳本已存在，但「可播錄影」不等於「恐慌動畫已接通」：NPC Motion List／Action Name 的 Inspector 資產設定仍需確認；玩家衝刺動畫也不屬於 NPC 動作控制器。
- 分支盤點：目前 `main` 為 `20331d1b`；`crazy-mode-v2` 以目前 main 為父提交，往前一個 Crazy Mode 提交，改動 `NetworkWorld` 的場景重設／FixedUpdateNetwork／出口判定，並改動 `LobbySessionState` 的勝負與倒數。`crazy-mode` 則是較舊且分歧的支線。
- 使用者已確認 Crazy Mode 測試分支是 `crazy-mode-v2`。
- 已選擇整合順序：保留 `crazy-mode-v2` 作為 VR 測試基線，Buff 分支以它為起點；先測 Crazy Mode 基線，再測包含技能的整合版本。
- Crazy Mode 分支的 stash 另有 `Assets/XR/Settings/OpenXRPackageSettings.asset` 變更；此為現存使用者狀態，未檢查套用或修改。
- 開始規劃時來源分支為 `main` 且沒有既有變更；目前只新增這份未追蹤規劃 brief，尚未修改遊戲實作。

## 設計方向

首版完成個別玩家的 Sprint、Shield、護盾破裂無敵／逃生衝刺及 HUD。護盾觸發時保留一個事件／介面接點，讓後續可以接入附近 NPC 的恐慌反應；首版 NPC 不因護盾破裂改變行為，因此暫不提供「趁羊群騷動重新混入」的掩護效果。

技能資料流（已同意伺服器權威）：`PlayerGameplay` 的採果請求經 `NetworkWorld` 驗證後，按 `RpcInfo.Source` 累計個人採果數並即時解鎖對應技能；X 的衝刺請求也由 `NetworkWorld` 驗證可用次數及遊戲階段。`ItemProjectile` 命中 VR 玩家後沿用 `NetworkWorld.TryEliminateVRPlayer`，由伺服器先消耗護盾並管理無敵時間及自動逃生衝刺，否則才執行淘汰。只有該 VR 玩家收到能力狀態供本機移動與 HUD 使用，不向 CCTV 暴露未觸發護盾；回合重置清除個人計數及技能狀態。

速度效果：X 技能做短暫速度倍率，不代替既有 Run 輸入，也不改變手臂擺動所決定的移動方向。附件指定 X；目前 XR `Sprint` Input Action 綁到 trigger，因此規劃新增獨立技能輸入接點，保留原有 Run 控制。

| 階段 | 玩家技能 | NPC 反應 | 結果 |
| --- | --- | --- | --- |
| 首版（已同意） | 衝刺、護盾、無敵、逃生衝刺與 HUD | 護盾破裂時不改變 NPC | 先交付玩家能力；暫缺羊群掩護 |
| 後續整合 | 沿用首版技能 | 附近 NPC 依機率奔跑、僵住或維持行為 | 完成規格中的重新混入掩護 |

## Implementation plan

1. **沿用整合後分支。** 使用者已把 `crazy-mode-v2` 整合到 `VR-skill`，目前工作目錄在 `VR-skill` 且 HEAD 為 `40ce9741`。本次只在此分支實作，不切分支、不合併、不提交；Crazy Mode 的 VR 測試仍由使用者後續執行。
2. **確認正式遊戲接線。** 先核對目前使用的 Build Settings／場景流程、持續存在的本機 VR rig、正式 HUD Canvas 及動作輸入綁定。Build Settings 同時啟用 `_flow test/MainGame` 與 `Haohao_MainGame`；`ConnectionTestClient` 是 Editor 測試工具引用的 prefab，不能直接當成唯一正式接線點。
3. **建立伺服器採果資格。** 在 `NetworkWorld.RPC_RequestCollect` 的伺服器驗證成功路徑，按 `RpcInfo.Source` 記錄個人採果數；第 1 顆發護盾、第 2 顆發衝刺。保持全隊 `RequiredFruitCount = 3` 及整合後 Crazy Mode 行為不變；在 `BeginSceneLoad` 清除個人進度與技能狀態。
4. **接入護盾和命中判定。** 在 `NetworkWorld.TryEliminateVRPlayer` 讓 State Authority 優先消耗一次護盾，啟動 3 秒無敵及自動 2 秒逃生衝刺；無敵期間重複命中不淘汰，效果結束後按原流程處理命中。首版不廣播未觸發護盾，也不改變 NPC 行為。
5. **接入 X 衝刺和速度效果。** 新增獨立 X 技能輸入及伺服器請求／驗證；保留現有 trigger Run 與 Crouch 綁定。使用可調整的 3 秒與初始建議 1.8 倍速度倍率；若和逃生衝刺重疊，依附件取有效倍率較高者，不把兩種技能倍率相乘。玩家仍以手臂擺動或原有移動輸入控制方向。
6. **配置本機 HUD 與回饋。** 沿用正式 VR HUD Canvas，顯示固定三槽的主動衝刺、護盾、逃生衝刺狀態；倒數讀取技能實際剩餘時間。HUD、提示、聲音、震動及光暈只呈現本機狀態，不出現在 CCTV。Inspector 欄位及資源引用沿用附件的可調設定和既有 prefab 結構。
7. **靜態檢視並交付手動驗收清單。** 檢查採果重複請求、多人同時採果、玩家淘汰、回合重設、狀態只傳給本人及 HUD／移動倍率來源一致；不在此工作流程啟動 Unity 或執行 Editor／Runtime 測試。

## Acceptance criteria

- 個人第 1 顆蘋果立即解鎖一次性護盾；個人第 2 顆立即解鎖一次 X 主動衝刺；沒有自己採果的玩家不取得這些能力。
- 全隊三顆仍依既有規則進入 Crazy Mode；採果者和技能狀態不會跨回合殘留。
- 主動衝刺預設 3 秒，速度倍率起始建議 1.8；技能不強迫玩家移動或轉向，不改變普通 Run/Crouch 輸入，使用後不能再次使用。
- 護盾只擋第一次致命攻擊；護盾破裂立即提供 3 秒無敵及 2 秒自動逃生衝刺（起始建議 2.0 倍），效果不相乘；HUD 倒數與實際效果相符。
- 已觸發護盾才可讓本人看到破裂回饋；獵人不會從 CCTV 或額外狀態得知護盾仍可用。
- 首版護盾破裂不觸發 Panic State；存活、淘汰、Crazy Mode、收集及回合勝負原有流程保持有效。

## Verification

- 靜態檢視：確認權威端採果紀錄與技能轉換、狀態重設、命中攔截和本機呈現的資料流；檢查 diff 及序列化資產引用。
- 使用者手動驗收：至少測試一位玩家採前兩顆（先得護盾、再得衝刺）、多位玩家各採一顆、護盾受擊／無敵結束後受擊、主動和逃生衝刺重疊、CCTV 不顯示護盾、回合重開狀態清空，以及全隊三顆既有 Crazy Mode 流程。
- Unity 編譯、VR 舒適度、實機輸入和多人同步由使用者在 Editor／頭盔及多客戶端手動驗證。

## Implementation status

- 已確認 `NetworkSceneSettings` 指向 `Assets/_Project/Scenes/_flow test/Lobby.unity` 與 `MainGame.unity`；技能 HUD 的持續本機玩家端由 `_flow test/Menu_VRClient.unity` 的 `ConnectionManager`／`PlayerGameplay` 管理。
- 首版程式已落在 `NetworkWorld`、`VRNetworkAvatar`、`PlayerGameplay`、`ConnectionManager` 與 `SheepArmSwingLocomotion`。只修改 `_flow test/Menu_VRClient.unity` 的 HUD Inspector 預設，以及共用 `LobbySessionState` prefab 的伺服器技能數值；未修改其他場景或羊模型 prefab。
- HUD 使用本機羊的 `Player_UI` Canvas 建立三個固定技能槽，並提供頭部視角位置／距離／縮放、圖示與按鍵提示、狀態淡化、倒數環、解鎖／破盾訊息、破盾邊緣提示及控制器震動設定。專案目前沒有技能專用音效檔，音效欄位可在 Inspector 指派但本次保持空白。
- Panic State 保持延後。Unity 編譯、VR 頭盔與多人驗收尚未執行，依專案規則交由使用者手動測試。

## Deferred

- Panic State 的 NPC 反應、附近範圍、機率、恢復時間及 run 動作接線，待玩家技能首版完成並確認錄影動作可用性後再排入。

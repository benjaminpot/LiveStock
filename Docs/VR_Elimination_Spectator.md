# VR 淘汰與觀戰

`_flow test/Menu_VRClient` 的 `ConnectionManager` 持有本機 VR Rig、`PlayerGameplay` 和 `VRSpectatorController`。命中判定仍由主機的 `ItemProjectile → NetworkWorld.TryEliminateVRPlayer` 處理；主機移除被淘汰玩家的網路羊並同步 `AliveVRPlayerCount`。淘汰 RPC 只送死亡提示給被射殺者；如果那是最後一位存活玩家，則直接進入結算畫面。

死亡當下，玩家停留在原位置；頭盔前方顯示半透明黑色遮罩、`YOU DIED` 和「A 進入觀戰模式」。本機移動、選點與互動元件停用，網路姿態輸入停止。按右手 A 一次後，遮罩消失，觀戰鏡頭對齊另一位存活玩家同步的 `CenterEyeAnchor` 位置與完整轉向；羊模型的 `HeadTarget` 仍只供 IK。左手 X 切上一位，右手 A 切下一位。觀戰者本機的羊、手與控制器視覺隱藏，目標羊的模型只在觀戰者本機隱藏以避免遮住鏡頭。重設淘汰狀態時恢復原本啟用的輸入與視覺元件。

`Start Game` 由主機開始 3:00 倒數，至少須有一位已載入地圖的 VR 玩家。倒數到零或最後一位 VR 玩家遭射殺、斷線，主機只結算一次獵殺方勝利，並停止角色輸入、收集與射擊。所有仍在線的 VR 玩家看到 `YOU LOSE` 結算遮罩，可按 A 返回選單；最後一位被射殺者直接看到結算，不必先進入觀戰。獵殺方網頁看到「獵殺方獲勝」，網頁觀眾看到中立的「本局結束：獵殺方獲勝」，皆可按按鈕離開房間。倒數顯示於 VR 與網頁狀態欄。

VR 玩家進入 Lobby 或 MainGame 時，依 Fusion 玩家編號在同一個 `VRSpawnPoint` 右側間隔 2.5 公尺出生；本機 Rig 與主機網路羊使用同一位置，避免多位玩家模型重疊。Server 面板同時顯示連線數、已載入數、實際 Avatar 數與存活 VR 數，供雙人測試區分連線成功與角色生成成功。

VR Preview 可用鍵盤 `A` 進入／切下一位、`X` 切上一位，方便在沒有頭盔的 Mac 上檢查狀態與文字。頭盔雙眼遮罩、鏡頭對齊與快速轉頭舒適度仍須用實機驗證。

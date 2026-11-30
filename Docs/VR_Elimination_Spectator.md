# VR 淘汰與觀戰

`_flow test/Menu_VRClient` 的 `ConnectionManager` 持有本機 VR Rig、`PlayerGameplay` 和 `VRSpectatorController`。命中判定仍由主機的 `ItemProjectile → NetworkWorld.TryEliminateVRPlayer` 處理；主機移除被淘汰玩家的網路羊並同步 `AliveVRPlayerCount`。只有該玩家的客戶端收到淘汰 RPC 後會進入死亡畫面。

死亡當下，玩家停留在原位置；頭盔前方顯示半透明黑色遮罩、`YOU DIED` 和「A 進入觀戰模式」。本機移動、選點與互動元件停用，網路姿態輸入停止。按右手 A 一次後，遮罩消失，觀戰鏡頭對齊另一位存活玩家的同步頭部位置與方向；左手 X 切上一位，右手 A 切下一位。觀戰者本機的羊、手與控制器視覺隱藏，目標羊的模型只在觀戰者本機隱藏以避免遮住鏡頭。重設淘汰狀態時恢復原本啟用的輸入與視覺元件。

VR Preview 可用鍵盤 `A` 進入／切下一位、`X` 切上一位，方便在沒有頭盔的 Mac 上檢查狀態與文字。頭盔雙眼遮罩、鏡頭對齊與快速轉頭舒適度仍須用實機驗證。若沒有可觀戰玩家，顯示等待文字；正式敗北畫面留待後續實作。

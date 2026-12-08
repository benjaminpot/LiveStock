# 蘋果咬合音效

玩家吃蘋果時，每次咬合播放一次 `apple_bite`，讓食用過程有即時回饋；正在吃的玩家和附近玩家都能從蘋果位置聽到 3D 音效。

## In scope

- **觸發時機：** 玩家進入有效食用狀態後立即播放第一次咬合，之後等目前音效播完再播放下一次。停止食用時不再排下一次；已開始的音效自然播完。
- **聽眾：** 吃蘋果的玩家及附近玩家。音效從蘋果位置播放，依現有 3D 音效設定隨距離衰減。
- **判定來源：** 沿用伺服器的食用判定。玩家須在蘋果附近並低頭，`NetworkWorld` 才會推進 `FruitPickup.EatProgress`；停止條件時進度消退。流程位於 [NetworkWorld.cs](../Assets/_Project/Scripts/Multiplayer/NetworkWorld.cs) 與 [FruitPickup.cs](../Assets/_Project/Scripts/PCVersion/GamePlay/FruitPickup.cs)。
- **音訊素材：** 使用 `Assets/_Project/音效/apple bite.mp3`，目前約 0.39 秒，Importer 設為 3D 音效。
- **同步方式：** 不新增咬合事件同步。各端依已同步的 `EatProgress` 上升，在本地蘋果 3D `AudioSource` 播放；各端收到進度的時間略有差異，因此播放時機可能稍有偏差。
- **真偽蘋果：** 咬合音效在假蘋果揭露前與一般蘋果相同，避免音效提前暴露真假。

## 驗收方式

- 玩家開始有效食用時立即聽到一聲；持續低頭時每次音效結束後接續一聲。
- 玩家離開範圍或不再低頭後，不再觸發新音效。
- 正在吃的玩家與附近玩家都能聽見，且音量隨距離降低。
- 真蘋果和假蘋果在揭露前播放相同咬合音效。

## 實作

- `FruitPickup.Render()` 依各端觀察到的 `EatProgress` 上升播放咬合音效；進度下降或停止上升後停止安排新音效。重播間隔採 `AudioClip.length`，不新增網路事件同步。
- `NetworkApple` Prefab 新增播放 `apple bite.mp3` 的 3D `AudioSource`，線性衰減距離為 1–12 公尺。

## 驗證狀態

- 已完成靜態 diff 與素材 GUID／Prefab 引用核對。
- 未啟動 Unity、編譯或執行 Play Mode；多人距離音效與食用中止行為待使用者手動驗證。

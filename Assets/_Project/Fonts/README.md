# Gameplay status font

`GameplayStatus.asset` is a static 1024×1024 TextMeshPro atlas for the gameplay status messages and ASCII used by the desktop test HUD. Only the existing `Player_UI/state` and desktop session status use this asset.

Source: [Noto Sans CJK TC Regular](https://github.com/notofonts/noto-cjk/blob/main/Sans/OTF/TraditionalChinese/NotoSansCJKtc-Regular.otf), licensed under the SIL Open Font License 1.1; see `Editor/LICENSE.txt`.

The original font is retained under `Editor/`. The static TMP asset has no runtime source-font reference and its glyph set does not include later elimination/spectator messages. `Resources/GameplayStatusCJK.otf` is a runtime copy of the same licensed font; `VRGameplayFont` creates a dynamic TMP asset from it and assigns it to the VR gameplay status and death/spectator UI. This keeps new Traditional Chinese messages readable in builds without relying on the removed `ConfigureFruitGameplay` generator.

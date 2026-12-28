# 配信コメント窓：フォント・文字色変更の実現性調査

## 現状（2026-11-03 時点のコードで確認）

| 項目 | 状態 | 根拠 |
|---|---|---|
| フォント-family | **既に変更可能**（設定→「配信」タブのフォントボタン + 内蔵フォントボタン） | `FormSettings.Display.cs` L108-113, `UseConfig.StreamFontName` |
| サイズ | **既存**（0=コメント欄と同じ〜48px） | `StreamSizes`, `StreamFontSize` |
| 「縁取り」スキンの文字色 | 固定（本文=白、メタ=#D6DEE9、縁=黒） | `FormStreamOverlay.cs` L75-76, `Style()` L104-111 |
| スキン12種の文字色・面板色 | **固定**（`StreamTemplates.For()` の `Look` にハードコード） | `StreamTemplates.cs` L32-57 |
| chat/vertical の本文色 | 白固定、名前は投稿者IDのハッシュ色 | `StreamTemplates.cs` L230, L277 |

→ **「フォントは変更できる」が、「文字色」はスキン種別ごとにソースへ焼き込みで、UIから変える手段が無い。**

## 実装は可能。方式は2つ

### 案A: オーバーライド方式（推奨・低リスク）
`UseConfig` に上書き用フィールドを追加し、**未設定なら従来どおりのスキン色**を使う：

- `StreamTextColorHtml`（本文色, ""=スキン既定）
- `StreamMetaColorHtml`（表示項目行の色, ""=既定）
- 任意: `StreamPanelFillColorHtml`（吹き出し面板）/ `StreamEdgeColorHtml`（枠線）

変更先:
1. `StreamTemplates.cs`: `Look For()` → `For(template, config)` とし、末尾で override を当てる。`Chat`/`Vertical` に本文色引数を追加（数行）。`PersonFill/PersonMeta` 使用中のスキン（pop/talk/chat等）は「投稿者色優先」か「上書き優先」を決める必要あり
2. `FormStreamOverlay.cs`: `Style(..., Color)` の色を override 参照に。`RenderKey()` に新フィールドを追加しないと**再描画されず色が変わらない**（L35-37）
3. `FormSettings.Display.cs`: 「配信」タブのスキンコンボの下に「文字の色…」ボタン×2（既存の `ColorDialog`+`Swatch`+`Html()`/`ParseColor()` パターンをそのまま流用、テーマカラー機能 L73-77 と同型）+「リセット」
4. メイン窓の「表示設定」メニュー（`FormMain.Stream.cs` の `AddStreamLookItems`）にも色サブメニューを足すとツールバーから即変更可

**工数目安: 1〜2時間程度＋回帰テスト追記。** テロップ描画本体（GDI+）は触らず、色だけ差し替えなので OBS 透過キャプチャへの影響なし。

### 案B: スキンごとに全色編集可能（高コスト）
`Look` の全項目（Fill/Fill2/Edge/Glow/Meta/Body/Accent）を `Dictionary<skinId, colorHtml>` で永続化し、設定に「スキンごとの色パレット」ダイアログを追加。灵活だがUIが重くなり、Person* 系スキンの配色ロジックとの整合を取る必要がある。

## 注意点
- **XmlSerializer の後方互換**: `UseConfig` は public フィールドの XML 序列化。既存 Application.cfg に無い新フィールドは既定値で読めるので追加自体は安全
- **RenderKey 更新を忘れると色変更が画面に反映されない**（一番ハマりやすい所）
- UiRegressionTests L574-586 が stream font defaults を検証中。テストビルドは手動 csc（HANDOFF.md 参照）。MSBuild は VS 18 Community に存在確認済み

# Changelog

この形は [Keep a Changelog](https://keepachangelog.com/ja/1.1.0/) に合わせています。

## [Unreleased]

### Added

- 本体(Phase 1〜3)。端末で「映す」を押すと、カメラの映像が PC のウィンドウに出る。
  - 端末(`io.github.takosasidev.campane`): ペアリング、映す画面(「送信中」の帯、止める、カメラの切り替え、大きさ、フレームレート 15/30)、設定。カメラは GL を中継して圧縮する(dtab ではカメラをエンコーダーに直接向けられないため)。裏に回るとカメラを閉じる。
  - PC(`CamPane.App`): トレイ、メイン、映像のウィンドウ(常に手前・左右の反転・90 度の回転・枠なし・撮る・診断。キー T/M/R/B/S/Esc)、日本語と英語。接続の部品は DeskSlate の `Link`(`9965eec`)から写した。
  - 復号は、VUI の無い SPS に `max_num_reorder_frames=0` を書き足し、1 サンプル 1 枚で入れる(dtab の映像で 1 枚目から出る)。
  - `CamPane.Probe serve`: 窓を出さずに受けて、復号できた数・fps・遅れだけを出す(絵は保存しない)。
- アイコンと起動画面の絵(`tools/make_icons.py`)。
- ライセンスの本文(`licenses/`)。Windows の zip には、.NET のランタイムが取り込んでいる物の告知も入れる。v0.0.1 と v0.0.2 のリリースのページにも足した(zip と APK の中身は変えていない)。

## [0.0.2] - 2026-11-24

### Added

- PC の `decode`: 入れ方を 4 通りで比べる。(a) 今のまま (b) 低遅延の設定(`CODECAPI_AVLowLatencyMode`) (c) 低遅延のまま 1 枚の絵を 1 サンプルにまとめる (d) (c) に加えて SPS の VUI に `max_num_reorder_frames=0` を書き足す。最初の 1 枚までと、各絵が出るまでの溜めを出す。VUI の無い映像(dtab のエンコーダーの出力)では、(a)〜(c) で約 17〜35 枚溜まり、(d) で 1 枚になった。

## [0.0.1] - 2026-11-24

### Added

- Phase 0: PC 側の測定用ツール `CamPane.Probe` を追加(decoders / decode / show)。
- Phase 0: Android 側の測定用ツール(probe)を追加。カメラと H.264 のエンコーダーの一覧を出し、5 秒圧縮して生の H.264(Annex B)で保存する。経路は GL 経由(既定)と直接の 2 つ。権限は CAMERA だけで、通信しない。

[Unreleased]: https://github.com/takosasi-dev/cam-pane/compare/v0.0.2...HEAD
[0.0.2]: https://github.com/takosasi-dev/cam-pane/releases/tag/v0.0.2
[0.0.1]: https://github.com/takosasi-dev/cam-pane/releases/tag/v0.0.1

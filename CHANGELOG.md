# Changelog

この形は [Keep a Changelog](https://keepachangelog.com/ja/1.1.0/) に合わせています。

## [Unreleased]

## [0.1.1] - 2026-12-23

本体(PC と端末のアプリ)を初めて配る版。配る前の 0.1.0 は、作者の PC と dtab d-01J で、端末のカメラの映像が PC のウィンドウに出る所まで動いた。この版はそこから通信を直した物で、直した後の物は、自動テストと Android 7.0 のエミュレーターで確かめた所まで。Discord の画面共有や録画のソフトで取り込めるかは、まだ確かめていない。

### Added

- Release に、本体の Windows の zip(`CamPane-v0.1.1-win-x64.zip`。.NET 10 のランタイムごと入っている)と、端末の APK(`CamPane-v0.1.1-android.apk`。debug の鍵で署名した仮の物)。PC の測定用ツール(`CamPane.Probe.exe`)も、この zip に入っている。
- 本体(Phase 1〜3)。端末で「映す」を押すと、カメラの映像が PC のウィンドウに出る。
  - 端末(`io.github.takosasidev.campane`): ペアリング、映す画面(「送信中」の帯、止める、カメラの切り替え、大きさ、フレームレート 15/30)、設定。カメラは GL を中継して圧縮する(dtab ではカメラをエンコーダーに直接向けられないため)。裏に回るとカメラを閉じる。
  - PC(`CamPane.App`): トレイ、メイン、映像のウィンドウ(常に手前・左右の反転・90 度の回転・枠なし・撮る・診断。キー T/M/R/B/S/Esc)、日本語と英語。
  - 接続の部品は DeskSlate の `Link` から写し、DeskSlate v0.2.0 までの直しも入れた。PC のポートを変えてもつながる。接続が一瞬切れた後の同じ端末のつなぎ直しは、前の接続とすぐ入れ替わる。スリープからの復帰と、ポート・adb・保存の失敗から自分で戻る。つながっていない間は、端末側の口(adb reverse)を 60 秒ごとに張り直す。
  - PC が固まったり無線が切れたりすると、端末は 5 秒で気づいてカメラを閉じる(Android 7 の TLS の読みの待ち時間は、映像を送り続けている間は切れないので、自分で数える)。
  - 復号は、VUI の無い SPS に `max_num_reorder_frames=0` を書き足し、1 サンプル 1 枚で入れる(dtab の映像で 1 枚目から出る)。
  - `CamPane.Probe serve`: 窓を出さずに受けて、復号できた数・fps・遅れだけを出す(絵は保存しない)。
- アイコンと起動画面の絵(`tools/make_icons.py`)。
- ライセンスの本文(`licenses/`)。Windows の zip には、.NET のランタイムが取り込んでいる物の告知も入れる。v0.0.1 と v0.0.2 のリリースのページにも足した(zip と APK の中身は変えていない)。Microsoft の API の説明文が入る `.pdb` 2 つは、Windows の zip に入れていない。

## [0.0.2] - 2026-11-24

### Added

- PC の `decode`: 入れ方を 4 通りで比べる。(a) 今のまま (b) 低遅延の設定(`CODECAPI_AVLowLatencyMode`) (c) 低遅延のまま 1 枚の絵を 1 サンプルにまとめる (d) (c) に加えて SPS の VUI に `max_num_reorder_frames=0` を書き足す。最初の 1 枚までと、各絵が出るまでの溜めを出す。VUI の無い映像(dtab のエンコーダーの出力)では、(a)〜(c) で約 17〜35 枚溜まり、(d) で 1 枚になった。

## [0.0.1] - 2026-11-24

### Added

- Phase 0: PC 側の測定用ツール `CamPane.Probe` を追加(decoders / decode / show)。
- Phase 0: Android 側の測定用ツール(probe)を追加。カメラと H.264 のエンコーダーの一覧を出し、5 秒圧縮して生の H.264(Annex B)で保存する。経路は GL 経由(既定)と直接の 2 つ。権限は CAMERA だけで、通信しない。

[Unreleased]: https://github.com/takosasi-dev/cam-pane/compare/v0.1.1...HEAD
[0.1.1]: https://github.com/takosasi-dev/cam-pane/compare/v0.0.2...v0.1.1
[0.0.2]: https://github.com/takosasi-dev/cam-pane/releases/tag/v0.0.2
[0.0.1]: https://github.com/takosasi-dev/cam-pane/releases/tag/v0.0.1

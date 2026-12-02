# CamPane の通信の決まり

端末(Android)と PC(Windows)の間の決まり。枠・TLS・ペアリング・探索・adb の扱いは TabSpan と同じで、違うのはポート・探索の合言葉・`Hello` の中身・映像の向きだけ。
バイト列の正は `docs/test-vectors/frames.json`(PC と端末の両方のテストが同じ中身を使う)。

## つなぎ方

| 項目 | 値 |
|---|---|
| ポート(既定) | 47817(TCP。LAN の探索を開いているときは同じ番号の UDP も) |
| 待ち受け | 既定は `127.0.0.1` だけ(USB = `adb reverse tcp:47817 tcp:47817`)。LAN は設定で開いたときだけ |
| TLS | 1.2 と 1.3。PC がサーバー(ECDSA P-256 の自己署名、10 年)。端末は証明書の DER の SHA-256(指紋)で照合する |
| 探索(LAN) | 端末 → `255.255.255.255:47817`(UDP)に ASCII の 1 行 `CAMPANE-DISCOVER 1 <deviceId>`。PC → 送り元へ `CAMPANE-HERE 1 <pcInstanceId> <tcpPort>`。台帳に無い端末・形の合わない行・512 バイトを超える物には返事をしない |
| 端末のアプリ | `io.github.takosasidev.campane`(起動の component は `io.github.takosasidev.campane/.MainActivity`) |

## 枠

`[type: u8][length: u32 BE][payload: length バイト]`。`length` の上限は 4 MiB(4194304)。超えた枠は中身を読まずに接続を閉じる。
制御の payload は UTF-8 の JSON(BOM なし)。キーは camelCase、`null` の項目は書かない(`Notice.value` の `null` だけは書く)。
日本語と Base64 の `+` `/` は `\uXXXX` にしない。整数はビッグエンディアン。時刻は µs で、送る側の単調な時計の値。知らない type の枠は読み飛ばす。

| type | 名前 | 向き | payload |
|---|---|---|---|
| 0x01 | Hello | 端末 → PC | JSON(下) |
| 0x02 | HelloAck | PC → 端末 | JSON `{ ok, reason?, pcInstanceId, pcName, appVersion, touchEnabled }`。`touchEnabled` は形だけ残し、いつも `false` |
| 0x03 | PairRequest | 端末 → PC | JSON `{ protocolVersion, deviceId, deviceName, clientNonce }` |
| 0x04 | PairChallenge | PC → 端末 | JSON `{ pcInstanceId, pcName, serverNonce }` |
| 0x05 | PairAccept | PC → 端末 | JSON `{ token }` |
| 0x06 | PairReject | PC → 端末 | JSON `{ reason }` |
| 0x10 | StreamConfig | 端末 → PC | JSON `{ width, height, fps, profile, sps, pps, camera, rotationDegrees }` |
| 0x11 | VideoFrame | 端末 → PC | バイナリ `[seq: u32][flags: u8][captureUs: i64][sendUs: i64][data]` |
| 0x12 | RequestKeyframe | PC → 端末 | 空 |
| 0x13 | Stats | PC → 端末 | JSON `{ shown, dropped, decoderErrors }`(1 秒ごと) |
| 0x30 | Ping | PC → 端末 | `[t1: i64]` |
| 0x31 | Pong | 端末 → PC | `[t1: i64][t2: i64]`(t2 は端末の時計) |
| 0x3F | Bye | 両方 | JSON `{ reason }` |
| 0x40 | Notice | PC → 端末 | JSON `{ kind, value }`。`kind` は `stop` だけで、バイトは `{"kind":"stop","value":null}` |

JSON のキーは上の表の順に書く(PC はこの順で書く。読む側は順を問わない)。

PC から端末へ送るのは HelloAck・PairChallenge・PairAccept・PairReject・RequestKeyframe・Stats・Ping・Bye・Notice(stop) だけ。PC から端末のカメラを開かせる指示は無い(カメラを開くのは端末の画面の「映す」だけ)。

### Hello

```json
{"protocolVersion":1,"app":"campane","deviceId":"<UUID>","token":"<Base64(32 バイト)>","deviceName":"<機種名>","appVersion":"0.1.0"}
```

- TabSpan の Hello から `screen` と `decoder` を除き、`app` を足した物。ペアリングの前は `token` を書かない。
- PC は `app` が無い・`campane` でない `Hello` に、トークンを照合する前に `HelloAck(ok=false, reason=version)` を返して閉じる。

### reason

`version` `auth` `busy` `blocked` `unpaired` `usb_only` `not_accepting` `full` `denied` `decoder` `shutdown` `user`(意味は TabSpan と同じ)。
CamPane の PC は、`StreamConfig` が範囲の外・読めないときに `Bye(reason=decoder)` で閉じる。

## 映像

- 向きは端末 → PC。端末は認証の後に `StreamConfig` を送り、続けてキーフレームから `VideoFrame` を送る。`StreamConfig` の前に `VideoFrame` を送らない(PC は捨てる)。
- `StreamConfig`
  - `width` `height` は 16〜4096、`fps` は 1〜60、`rotationDegrees` は 0・90・180・270。外れたら PC は `Bye(reason=decoder)` で閉じる。
  - `profile` は `baseline` `main` `high`、`camera` は `back` `front`。
  - `sps` `pps` は開始コードの無い NAL を Base64。
  - `rotationDegrees` は、端末が絵をどれだけ(時計回りに)回して見るべきと考えているか。PC はこれに自分の回転の設定を足して描く。
  - カメラ・大きさ・フレームレートを切り替えたら送り直し、`seq` を 0 に戻してキーフレームから再開する。
- `VideoFrame`
  - `flags` の bit0 がキーフレーム。
  - `data` は **1 アクセスユニット丸ごとの Annex B**(開始コード付き。1 枚が 2 スライスなら 2 スライスとも 1 つの `VideoFrame` に入れる)。キーフレームの `data` には SPS・PPS を前に付ける。
  - `seq` は `StreamConfig` ごとに 0 から 1 ずつ増やす。PC は `seq` の飛びを見たら、次のキーフレームまで捨てて `RequestKeyframe` を送る。
- `RequestKeyframe` を受けたら、端末は次のフレームをキーフレームにする。PC は 1 秒に 1 回までしか送らない(復号のエラー・映像の窓を元に戻したとき・`seq` の飛び)。
- PC は復号のエラーが 10 秒に 3 回続くと `Notice(stop)` を送る。映像の窓を閉じたとき・Esc・トレイの「映像を止める」でも `Notice(stop)` を送る。
  `Notice(stop)` を受けた端末はカメラを止める。PC は次の `StreamConfig` まで `VideoFrame` を捨てる。
- 時刻: PC は `Ping`/`Pong` から時計のずれ `offset = t2 - (t1 + rtt / 2)`(直近 5 回の中央値)を出し、送信から表示までを `(表示の時刻 + offset) - sendUs` で測る。
- 1 秒ごとの `Stats`: `shown` はその 1 秒に PC の窓に出した数(最小化中は 0)、`dropped` は捨てた数、`decoderErrors` は復号のエラーの数。

## ペアリング

TabSpan の §9.4 と同じ。6 桁は `SHA-256(証明書の DER ‖ deviceId の UTF-8 ‖ clientNonce ‖ serverNonce)` の先頭 4 バイト(BE の符号なし)を 1,000,000 で割った余りを 6 桁(頭を 0 で埋める)。
ペアリングは USB(リモートがループバック)のときだけ。受け付けは PC の「端末を追加」を開いている最大 120 秒の間。

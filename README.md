# Web会議レコーダー（Windows）

ヘッドセットで参加している Web 会議（Teams / Zoom / Google Meet など）を、**相手の声と自分の声の両方**を含めて録音する Windows デスクトップアプリです。

## 仕組み

| 録音対象 | 取得方法 |
|---|---|
| 相手の声 | ヘッドセットの**出力（スピーカー）デバイス**を WASAPI ループバックで取得 |
| 自分の声 | ヘッドセットの**入力（マイク）デバイス**を WASAPI で取得 |

2 つをリアルタイムにミックスして 1 本のステレオ WAV（16bit）に保存します。
ステレオミキサーなどの仮想デバイスや追加ドライバーは不要です。

- 何も再生されていない間は WASAPI ループバックがデータを返さないため、録音中は選択した出力デバイスに無音を流し続けて、録音が途切れないようにしています。
- 出力とマイクのサンプリングレートが異なる場合は、マイク側を出力側に合わせてリサンプルします。

## 機能

- 出力デバイス／入力デバイスの選択（初期値は Windows の「既定の通信デバイス」）
- マイク音量の調整（0〜300%）
- 相手・自分の音声レベルメーター
- 音量の自動調整（ON/OFF 切替、録音中も可）: 相手の声と自分の声をそれぞれ聞き取りやすい大きさにそろえ、NotebookLM などでの文字起こし精度を上げる。無音の間は持ち上げず、音割れも防ぐ
- 相手の声・自分の声を個別ファイルにも保存（文字起こしや話者分離に便利）
- 停止後の MP3 変換（Windows 標準の Media Foundation を使用。WAV も残ります）

保存先の既定は `ドキュメント\WebMeetingRecordings\会議_yyyyMMdd_HHmmss.wav` です。

## 使い方

1. Web 会議アプリで使っているのと同じヘッドセットを「相手の声（出力）」「自分の声（マイク）」で選ぶ
2. 「● 録音開始」を押す
3. レベルメーターが両方動くことを確認する
4. 会議が終わったら「■ 録音停止」を押す

## 注意事項

- ループバックは**その出力デバイスで鳴っているすべての音**を録音します（通知音・動画の音なども入ります）。
- マイクを Web 会議アプリ側でミュートしても、このアプリはマイクを直接録音するため自分の声は録音されます。
- 会議を録音する際は、参加者への告知・同意など、所属組織のルールや法令に従ってください。

## ビルド

必要環境: Windows 10/11、.NET 8 SDK

```powershell
dotnet run --project src/WebMeetingRecorder
```

配布用の単一 exe を作る場合:

```powershell
dotnet publish src/WebMeetingRecorder -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

GitHub に push すると GitHub Actions（`.github/workflows/build.yml`）が Windows 上でビルドし、
`WebMeetingRecorder-win-x64` という名前の成果物（exe）をダウンロードできます。

## 使用ライブラリ

- [NAudio](https://github.com/naudio/NAudio) 2.2.1（MIT License）

# iPhone へ送る機能 実装計画

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 同じ Wi-Fi の iPhone へ、QR コード経由で録音の MP3 を送れるようにする。あわせて、NotebookLM へ渡すための iPhone 側の手順書を整える。

**Architecture:** 次の部品に分けて作る。
- 純粋ロジック: 一覧作成の `RecordingCatalog`、HTML 生成の `PhonePages`、MP3 変換の `Mp3Converter`
- `TcpListener` ベースの `LanFileServer`
- WinForms の `SendToPhoneForm`

サーバーは画面を開いている間だけ動かす。URL にはランダムトークンを入れ、プライベートアドレスからの接続だけを受け付ける。

**Tech Stack:** C# / .NET 8 WinForms、NAudio（MediaFoundation）、QRCoder（MIT、NuGet）、xUnit

**Spec:** `docs/superpowers/specs/2026-12-20-send-to-iphone-design.md`

## Global Constraints

- 作業ブランチは `feature/send-to-iphone`（main から作る）。main へは最後にユーザーの了承を得てから入れる。
- 新しいファイルは `src/WebMeetingRecorder/Transfer/`、テストは `tests/WebMeetingRecorder.Tests/Transfer/` に置く。名前空間は `WebMeetingRecorder`（既存に合わせる）。
- MP3 のビットレートは 128kbps（128_000）。NotebookLM の上限判定は 200_000_000 バイト超。
- 警告文: 「200MB を超えています（NotebookLM に入らない可能性があります）」
- ダウンロード名: `会議_yyyyMMdd_HHmmss.mp3` → `会議_yyyy-MM-dd_HHmm.mp3`。形式外は元の名前のまま。
- 送る対象: 保存フォルダ直下の `会議_*.mp3` のうち、`_相手` / `_自分` が付かないもの。録音中・変換中のパスは除外する。
- URL: `http://<IP>:<port>/<token>/`。トークンは 16 バイト乱数の base64url（パディングなし）。ポートは 8765 を試し、使えなければ 0（OS が割り当て）。
- ルート: `GET /<token>/`（一覧）、`GET /<token>/f/<n>`（MP3）、`GET /<token>/guide`（手順）。それ以外は 404、GET 以外は 405。1 リクエストごとに接続を閉じる。
- 自動停止: 最後のアクセスから 30 分。
- UI 文言・コメント・ドキュメントは日本語。

## Review Focus

- Safari が Range ヘッダ付きで要求してくる → 無視して 200 で全体を返す（Task 4 `RangeHeader_IsIgnoredAndFullFileReturned`）。
- ダウンロード中に iPhone 側でキャンセルされた → サーバーは落ちず、次の要求に応答する（Task 4 `ClientAbortMidDownload_ServerKeepsServing`）。
- ポート 8765 が使用中 → 別のポートで起動し、URL もそのポートになる（Task 4 `PreferredPortInUse_FallsBackToOtherPort`）。
- 一覧を作った後でファイルが消された → 404 を返し、クラッシュしない（Task 4 `FileDeletedAfterListing_Returns404`）。
- Safari の同時リクエスト（favicon など）→ 並行して処理できる（Task 4 `ConcurrentRequests_AllSucceed`）。

---

### Task 1: 送る対象の一覧（RecordingCatalog）

**Files:**
- Create: `src/WebMeetingRecorder/Transfer/RecordingCatalog.cs`
- Test: `tests/WebMeetingRecorder.Tests/Transfer/RecordingCatalogTests.cs`

**Interfaces:**
- Produces:
  - `internal sealed record SendableRecording(string Path, string DownloadName, long Size, DateTime RecordedAt, bool ExceedsNotebookLmLimit);`
  - `internal static class RecordingCatalog`
    - `public const long NotebookLmLimitBytes = 200_000_000;`
    - `public static IReadOnlyList<SendableRecording> ListSendable(string folder, IReadOnlySet<string> excludedPaths)`: 新しい順。RecordedAt はファイル名から取り、取れなければ LastWriteTime。
    - `public static IReadOnlyList<string> ListWavWithoutMp3(string folder, IReadOnlySet<string> excludedPaths)`: ミックスの WAV のうち、同名の .mp3 がないもの。
    - `public static string ToDownloadName(string fileName)`
  - excludedPaths は `StringComparer.OrdinalIgnoreCase` の集合で、フルパスで比較する。

- [ ] **Step 1: テストを書く**（一時フォルダにダミーファイルを作る）

```csharp
ToDownloadName_FormatsDateTime()            // "会議_20261220_153012.mp3" → "会議_2026-12-20_1530.mp3"
ToDownloadName_LeavesUnknownFormat()        // "memo.mp3" → "memo.mp3"
ListSendable_OnlyMixMp3_NewestFirst()       // 会議_20261220_100000.mp3, 会議_20261221_090000.mp3,
                                            // 会議_20261221_090000_相手.mp3, 会議_20261221_090000_自分.mp3, 会議_20261222_080000.wav
                                            // → 2 件、[0] が 20261221 のほう
ListSendable_SkipsExcludedPaths()           // 除外集合に入れた mp3 は出ない（大文字小文字は無視）
ListSendable_FlagsOver200MB()               // SetLength(200_000_001) → ExceedsNotebookLmLimit=true、200_000_000 → false
ListWavWithoutMp3_CountsOnlyMixWithoutMp3() // A.wav+A.mp3、B.wav のみ、B_相手.wav → [B.wav] のみ
ListWavWithoutMp3_SkipsExcludedPaths()
MissingFolder_ReturnsEmpty()                // 存在しないフォルダ → 空、例外なし
```

- [ ] **Step 2:** `dotnet test tests/WebMeetingRecorder.Tests` を実行する。Expected: `RecordingCatalog` 未定義でビルドエラー。
- [ ] **Step 3:** `RecordingCatalog` を実装する。
- [ ] **Step 4:** テストを実行する。Expected: 全件 PASS。
- [ ] **Step 5:** コミットする（`送る対象の一覧 RecordingCatalog を追加`）。

### Task 2: MP3 変換の共通化（128kbps、一時ファイル経由）

**Files:**
- Create: `src/WebMeetingRecorder/Transfer/Mp3Converter.cs`
- Modify: `src/WebMeetingRecorder/MainForm.cs`
  - `ConvertToMp3Async` から `Mp3Converter.Convert` を使う。
  - `mp3Check` を `Checked = true` にする。
  - 変換中の WAV パスを `HashSet<string> busyPaths` に入れて、終わったら外す。
- Test: `tests/WebMeetingRecorder.Tests/Transfer/Mp3ConverterTests.cs`

**Interfaces:**
- Produces:
  - `internal static class Mp3Converter`
    - `public const int BitRate = 128_000;`
    - `public static string Convert(string wavPath)`: 戻り値は mp3 のパス。`<名前>.mp3.tmp` に書いてから `File.Move(..., overwrite: true)` する。失敗時は tmp を消して例外を再送出する。
  - `MainForm` 内部: `private readonly HashSet<string> busyPaths`（Task 5 が参照する）

- [ ] **Step 1: テストを書く**

```csharp
Convert_ProducesMp3_AndLeavesNoTempFile() // 1 秒の 440Hz ステレオ 48kHz WAV を NAudio で作る → Convert
                                          // → .mp3 が存在し、サイズ > 0、.mp3.tmp がない
                                          // MediaFoundation が無い環境（COMException）では return する
Convert_InvalidWav_ThrowsAndLeavesNoTempFile() // 中身が壊れた .wav → 例外、.mp3 も .mp3.tmp もない
```

- [ ] **Step 2:** テストを実行する。Expected: ビルドエラー（未定義）。
- [ ] **Step 3:** 実装し、MainForm を修正する。
- [ ] **Step 4:** テストを実行し、`dotnet build src/WebMeetingRecorder -c Debug` も通す。Expected: 全件 PASS、警告 0。
- [ ] **Step 5:** コミットする（`MP3 変換を 128kbps・一時ファイル経由に共通化し、既定で ON にする`）。

### Task 3: 配信ページの HTML（PhonePages）

**Files:**
- Create: `src/WebMeetingRecorder/Transfer/PhonePages.cs`
- Test: `tests/WebMeetingRecorder.Tests/Transfer/PhonePagesTests.cs`

**Interfaces:**
- Consumes: Task 1 の `SendableRecording`
- Produces:
  - `internal static class PhonePages`
    - `public static string RenderIndex(IReadOnlyList<SendableRecording> items, string token)`
    - `public static string RenderGuide(string token)`
  - 両方とも完全な HTML 文書（UTF-8、`<meta name="viewport" ...>`）を返す。

- [ ] **Step 1: テストを書く**

```csharp
RenderIndex_LinksEachItemByIndex()    // 2 件 → href="/{token}/f/0" と "/{token}/f/1"、DownloadName を含む
RenderIndex_ShowsWarningOnlyForOverLimit() // 警告文（Global Constraints）が超過行にだけ出る（出現回数 1）
RenderIndex_EscapesHtml()             // DownloadName "a<b>&.mp3" → "a&lt;b&gt;&amp;.mp3"、生の "<b>" を含まない
RenderIndex_Empty_ShowsMessage()      // 0 件 → 「送れる録音がありません」を含む
RenderIndex_LinksGuide()              // href="/{token}/guide" を含む
RenderGuide_ContainsSetupSteps()      // 「会議録音」「送信済み」「ショートカット」「NotebookLM」を含む
```

- [ ] **Step 2:** テストを実行する。Expected: ビルドエラー。
- [ ] **Step 3:** 実装する。
  - 一覧は 1 行に「日付時刻・サイズ（MB）・ダウンロードボタン」を並べる。
  - ガイドの本文は設計メモの「iPhone 側の準備」と同じ内容にする。
  - `WebUtility.HtmlEncode` でエスケープする。
- [ ] **Step 4:** テストを実行する。Expected: PASS。
- [ ] **Step 5:** コミットする（`iPhone 向け配信ページの HTML 生成を追加`）。

### Task 4: LAN 配信サーバー（LanFileServer）

**Files:**
- Create: `src/WebMeetingRecorder/Transfer/NetworkAddress.cs`
- Create: `src/WebMeetingRecorder/Transfer/LanFileServer.cs`
- Test: `tests/WebMeetingRecorder.Tests/Transfer/NetworkAddressTests.cs`
- Test: `tests/WebMeetingRecorder.Tests/Transfer/LanFileServerTests.cs`

**Interfaces:**
- Consumes: Task 1 の `SendableRecording`、Task 3 の `PhonePages`
- Produces:
  - `internal static class NetworkAddress`
    - `public static bool IsPrivate(IPAddress a)`: 10/8、172.16/12、192.168/16、169.254/16、ループバック。IPv4 にマップされた IPv6 も判定する。
    - `public static IReadOnlyList<IPAddress> GetCandidateIPv4()`: 稼働中でゲートウェイがあり、仮想アダプタでないもの。Wi-Fi が先頭。
  - `internal enum RouteKind { Index, Guide, File, NotFound, MethodNotAllowed }`
  - `internal readonly record struct Route(RouteKind Kind, int Index = -1);`
  - `internal sealed class LanFileServer : IDisposable`
    - `public LanFileServer(Func<IReadOnlyList<SendableRecording>> listProvider, IPAddress? bindAddress = null, int preferredPort = 8765)`: bindAddress の既定は `IPAddress.Any`。テストでは Loopback を使う。
    - `public string Token { get; }`、`public int Port { get; }`（Start 後に有効）
    - `public DateTime LastActivityUtc { get; }`
    - `public event EventHandler<string>? StatusChanged`: 「○○ を送信中」「○○ を送信しました」「送信が中断されました」
    - `public void Start()`、`public void Stop()`
    - `public string BuildUrl(IPAddress ip)`
    - `public static Route ParseRoute(string method, string path, string token)`
    - `public static string ContentDisposition(string downloadName)`: `attachment; filename="<ASCII 代替>"; filename*=UTF-8''<percent-encoded>`

- [ ] **Step 1: 単体テストを書く**

```csharp
IsPrivate_Ranges()          // 10.0.0.1, 172.16.0.1, 172.31.255.255, 192.168.1.2, 169.254.1.1, 127.0.0.1, ::ffff:192.168.1.2 → true
                            // 8.8.8.8, 172.32.0.1, 11.0.0.1 → false
ParseRoute_Cases()          // ("GET","/T/","T")→Index, ("GET","/T/guide","T")→Guide, ("GET","/T/f/3","T")→File(3)
                            // ("GET","/X/","T")→NotFound, ("POST","/T/","T")→MethodNotAllowed,
                            // ("GET","/T/f/../x","T")→NotFound, ("GET","/T/f/-1","T")→NotFound, ("GET","/favicon.ico","T")→NotFound
ContentDisposition_EncodesUtf8() // "会議_2026-12-20_1530.mp3" → filename*=UTF-8''%E4%BC%9A%E8%AD%B0_2026-12-20_1530.mp3 を含み、
                                 // filename="..." の部分は ASCII だけ
Token_Is22CharBase64Url()   // 長さ 22、[A-Za-z0-9_-] のみ、2 回生成して異なる
```

- [ ] **Step 2: 結合テストを書く**（一時フォルダ、Loopback、HttpClient）

```csharp
Index_ReturnsHtmlWithItems()           // 200、text/html、DownloadName を含む
File_ReturnsBytesAndHeaders()          // 200、audio/mpeg、Content-Length 一致、本体バイト一致、Content-Disposition が attachment
WrongToken_Returns404()
IndexOutOfRange_Returns404()
Post_Returns405()
RangeHeader_IsIgnoredAndFullFileReturned()   // Range: bytes=0-9 → 200、全長
ClientAbortMidDownload_ServerKeepsServing()  // 1MB のファイルを ResponseHeadersRead で開き、少し読んで Dispose → 次の GET が 200
PreferredPortInUse_FallsBackToOtherPort()    // TcpListener で 8765 を占有 → Start → Port != 8765 で、GET が 200
                                             // （8765 が別プロセスで使用中なら、占有をスキップして Port>0 を確認）
FileDeletedAfterListing_Returns404()         // listProvider が返したファイルを消す → /f/0 が 404
ConcurrentRequests_AllSucceed()              // 5 並列で Index → すべて 200
Stopped_RefusesConnections()                 // Stop 後の GET で HttpRequestException
LastActivity_UpdatesOnRequest()
```

- [ ] **Step 3:** テストを実行する。Expected: ビルドエラー。
- [ ] **Step 4:** 実装する。
  - 受け付けは `AcceptTcpClientAsync` のループ。接続ごとに `Task.Run` で処理する。
  - リクエスト行とヘッダは空行まで読む（上限 8KB）。超えたら 400 を返して切断する。
  - 非プライベートアドレスからの接続は、即座に切断する。
  - ファイルは `FileStream`（`FileShare.ReadWrite | FileShare.Delete`）で `CopyToAsync` する。
  - `IOException` / `SocketException` は「送信が中断されました」を通知して握りつぶす。
- [ ] **Step 5:** テストを実行する。Expected: 全件 PASS。
- [ ] **Step 6:** コミットする（`LAN 配信サーバー LanFileServer を追加`）。

### Task 5: 送る画面（SendToPhoneForm）と組み込み

**Files:**
- Create: `src/WebMeetingRecorder/Transfer/SendToPhoneForm.cs`
- Modify: `src/WebMeetingRecorder/MainForm.cs`
  - 「iPhone に送る...」ボタンを openFolderButton の行に置く。録音中は無効にする。
  - 除外パスを提供する: 録音中の Mix・System・Mic のパスと busyPaths。
- Modify: `src/WebMeetingRecorder/WebMeetingRecorder.csproj`（QRCoder の PackageReference を最新の安定版で追加）
- Modify: `README.md`（使用ライブラリに QRCoder（MIT）を追加）

**Interfaces:**
- Consumes:
  - Task 1 の `RecordingCatalog.ListSendable` / `ListWavWithoutMp3`
  - Task 2 の `Mp3Converter.Convert`
  - Task 4 の `LanFileServer` / `NetworkAddress.GetCandidateIPv4`
- Produces: `internal sealed class SendToPhoneForm : Form`
  - `public SendToPhoneForm(string folder, Func<IReadOnlySet<string>> excludedPaths, Action<string, bool> setBusy)`: setBusy(path, true/false) は MainForm の busyPaths を更新する。

- [ ] **Step 1:** SendToPhoneForm を実装する。
  - 表示するもの:
    - QR（QRCoder の `PngByteQRCode` を Bitmap にして PictureBox に出す）
    - URL のラベル
    - IP の ComboBox（候補が 2 つ以上のときだけ表示）
    - 件数
    - 「MP3 がない録音: N 件 [MP3 に変換]」
    - 状態ラベル
  - Load で Start、FormClosed で Stop/Dispose する。
  - 1 分ごとのタイマーで、`LastActivityUtc` から 30 分経っていれば Stop し、「30 分操作がなかったため停止しました（開き直してください）」と表示する。
  - 変換は `Task.Run` でミックスごとに `Mp3Converter.Convert` を呼ぶ。変換中は busyPaths に入れる（MainForm から `Action<string,bool> setBusy` を渡す）。
  - 候補 IP が 0 件なら、「Wi-Fi に接続されていません」と表示してサーバーを起動しない。
- [ ] **Step 2:** MainForm に組み込み、ビルドとテストを通す。Expected: 警告 0、全テスト PASS。
- [ ] **Step 3:** ユーザーと実機で確認する。
  - 初回のファイアウォール許可
  - iPhone で QR → 一覧 → ダウンロード → 「ファイル」アプリに保存される
  - 30 分の自動停止は、時間を短くした一時ビルドでは確かめない。目視確認は省略する。
- [ ] **Step 4:** コミットする（`iPhone に送る画面を追加`）。

### Task 6: iPhone 側の手順書

**Files:**
- Create: `docs/iphone-setup.md`
- Modify: `README.md`（「iPhone に送る」節を追加し、手順書へリンクする。ファイアウォールの許可とパブリック Wi-Fi の注意も書く）

- [ ] **Step 1:** 手順書を書く。
  - Safari の保存先
  - フォルダ作成
  - ショートカットの 4 ステップ（アクション名は iOS 日本語表記）
  - Wi-Fi 接続時の個人用オートメーション
  - NotebookLM が共有メニューに出ない場合の代替手順
  - 内容は `PhonePages.RenderGuide` と一致させる。
- [ ] **Step 2:** ユーザーと実機で確認する。
  - ショートカットで NotebookLM に渡せるか（ネット接続時）
  - 結果に合わせて手順書とガイドページを直す。
- [ ] **Step 3:** 全テストを実行する（`dotnet test tests/WebMeetingRecorder.Tests`）。Expected: 全件 PASS。
- [ ] **Step 4:** コミットする（`iPhone 側の準備手順を追加`）。

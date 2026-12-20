# 音量自動調整 実装計画

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 録音中に相手・自分の音量をそれぞれ目標の大きさへ自動で近づける機能を追加し、画面で ON/OFF できるようにする。

**Architecture:** NAudio の `ISampleProvider` として `AutoGainSampleProvider` を新規作成する。これを `MeetingRecorder` の相手側チェーンと自分側チェーン（どちらも TapSampleProvider の手前）に挟む。ON/OFF は `Enabled` プロパティで切り替え、`MainForm` のチェックボックスから録音中も変更できる。

**Tech Stack:** C# / .NET 8 (net8.0-windows), WinForms, NAudio 2.2.1, xUnit

**Spec:** `docs/superpowers/specs/2026-12-20-auto-level-design.md`

## Global Constraints

- 目標 RMS: -20 dBFS。倍率の範囲: -12 dB 〜 +36 dB（0.251〜63.1 倍）。※当初 +18 dB、実測後に変更
- 判定ブロック: 50ms。ブロック RMS が -65 dBFS（マイク音量スライダー前の値で判定）未満なら倍率を上げない（目標倍率を保持）。
- 倍率の追従: 下げるときの時定数は 0.3 秒、上げるときは 1 秒。dB 単位で追従する。※当初 -50 dBFS・3 秒・線形追従、実測とレビュー後に変更
- リミッター: 出力の絶対値は 0.95 を超えない。
- UI 文言: 「音量を自動でそろえる（文字起こし向け）」。既定 ON。録音中も切り替え可。
- コード中のコメントや UI 文言は日本語（既存コードに合わせる）。
- `dotnet` が PATH に無い場合は `"C:\Program Files\dotnet\dotnet.exe"` を使う。

## Review Focus

- Read の count がブロック長（50ms）の倍数でない、または呼び出しごとにばらばら → ブロック境界をまたいでも RMS 計測が正しく続くこと（Task 1 のテスト `OddReadSizes_SameResultAsSingleRead`）。
- 44.1kHz と 48kHz の両方 → 時定数・ブロック長がサンプリングレートから計算されること（Task 1 のテストで 44100 も使う）。
- 小さい声で倍率が上がり切った直後に大声 → クリップせず 0.95 以下になること（`SuddenLoudBurst_NeverExceeds095`）。
- 録音中に UI スレッドから ON/OFF → `Enabled` は volatile で、OFF にしたら即座に素通しになること（`Disabled_PassesThroughUnchanged`）。
- source が要求より少ないサンプルしか返さない → 返した数だけ処理して、その数を返すこと（`OddReadSizes_SameResultAsSingleRead` で兼ねる）。

---

### Task 1: AutoGainSampleProvider とテスト

**Files:**
- Create: `src/WebMeetingRecorder/AutoGainSampleProvider.cs`
- Modify: `src/WebMeetingRecorder/WebMeetingRecorder.csproj`（`<InternalsVisibleTo Include="WebMeetingRecorder.Tests" />` を追加）
- Create: `tests/WebMeetingRecorder.Tests/WebMeetingRecorder.Tests.csproj`（net8.0-windows、xUnit、本体プロジェクトを ProjectReference）
- Create: `tests/WebMeetingRecorder.Tests/AutoGainSampleProviderTests.cs`
- Modify: `.github/workflows/build.yml`（publish の前に `dotnet test tests/WebMeetingRecorder.Tests` を追加）

**Interfaces:**
- Produces:
  - `internal sealed class AutoGainSampleProvider : ISampleProvider`
  - `public AutoGainSampleProvider(ISampleProvider source)`
  - `public bool Enabled { get; set; }`（volatile の backing field、既定 true）
  - `public float CurrentGain { get; }`（テスト・デバッグ用、現在の倍率）

- [ ] **Step 1: テストを書く**

テスト用ヘルパー: 配列を返す `ArraySampleProvider(float[] data, int sampleRate, int channels)` と、ステレオ正弦波生成 `Sine(double amp, double seconds, int sr)`、`RmsDb(float[] buf, int start, int count)`。

```csharp
[Theory, InlineData(48000), InlineData(44100)]
void QuietSpeech_IsBoostedTowardTarget(int sr)   // 振幅 0.03 の正弦波 10 秒 → 最後の 1 秒の RMS が -22〜-18 dBFS
[Fact] void LoudSpeech_IsReduced()                // 振幅 0.5 の正弦波 10 秒 → 最後の 1 秒の RMS が -22〜-18 dBFS
[Fact] void BelowGate_IsNotBoosted()              // 振幅 0.002 の正弦波 10 秒 → 出力 RMS / 入力 RMS が 0.95〜1.05
[Fact] void SuddenLoudBurst_NeverExceeds095()     // 振幅 0.03 を 5 秒 → 振幅 1.0 を 1 秒 → 全出力の max|x| <= 0.95f
[Fact] void Disabled_PassesThroughUnchanged()     // Enabled=false、振幅 0.03 を 2 秒 → 出力が入力と完全一致
[Fact] void OddReadSizes_SameResultAsSingleRead() // 同じ入力 3 秒を 1 回で Read した結果と、
                                                  // 長さ 37,1000,6,... を繰り返す Read の結果が 1e-6 以内で一致
```

- [ ] **Step 2: テストを実行して失敗を確認**

Run: `dotnet test tests/WebMeetingRecorder.Tests`
Expected: `AutoGainSampleProvider` が未定義でビルドエラー

- [ ] **Step 3: `AutoGainSampleProvider` を実装**

サンプル単位の処理（フレーム単位で全チャンネルに同じ倍率をかける）:

```
blockFrames = sampleRate * 0.05
フレームごとに:
  ブロック内の二乗和を加算。blockFrames に達したら:
    rms = sqrt(sum / (blockFrames*channels))
    rms >= 10^(-50/20) なら desired = clamp(10^(-20/20)/rms, 10^(-12/20), 10^(18/20))
    （それ以外は desired を据え置き）。二乗和をリセット
  coef = desired < gain ? attackCoef : releaseCoef   // coef = 1 - exp(-1/(τ*sampleRate))
  gain += (desired - gain) * coef
  y = x * gain
  limiter: peak = max|y|（フレーム内）。peak*limGain > 0.95 なら limGain = 0.95/peak（即時）
           そうでなければ limGain を 50ms の時定数で 1 へ戻す
  出力 = y * limGain
```

初期値は gain = desired = 1。`Enabled` が false の間は source をそのまま返し、gain・desired・limGain を 1 に、ブロックの計測をリセットする。これで再び ON にしたとき等倍から始まる。

- [ ] **Step 4: テストを実行して成功を確認**

Run: `dotnet test tests/WebMeetingRecorder.Tests`
Expected: 7 件すべて PASS（Theory 2 件を含む）

- [ ] **Step 5: CI に dotnet test を追加してコミット**

```bash
git add src tests .github
git commit -m "音量自動調整の AutoGainSampleProvider とテストを追加"
```

### Task 2: 録音処理と画面への組み込み

**Files:**
- Modify: `src/WebMeetingRecorder/MeetingRecorder.cs`
- Modify: `src/WebMeetingRecorder/MainForm.cs`
- Modify: `README.md`（「機能」に 1 行追加）

**Interfaces:**
- Consumes: Task 1 の `AutoGainSampleProvider(ISampleProvider)`、`Enabled`
- Produces: `MeetingRecorder.AutoLevelEnabled { get; set; }`（bool、既定 true。録音中に変更すると両方の AutoGainSampleProvider の Enabled に即反映。`MicGain` と同じパターン）

- [ ] **Step 1: MeetingRecorder に組み込む**

`Start` の中で次のようにする。
- 相手側: `systemChain = new AutoGainSampleProvider(ToStereo(...)) { Enabled = autoLevel }`
- 自分側: `micVolume` の後ろに AutoGainSampleProvider を挟み、それを `micTap` の source にする。

2 つはフィールドに保持し、`Cleanup` で null に戻す。

- [ ] **Step 2: MainForm にチェックボックスを追加**

`autoLevelCheck`（文言は Global Constraints のとおり、`Checked = true`）を mp3Check の次の行に `AddWide` で置く。CheckedChanged で `recorder.AutoLevelEnabled` に反映し、`StartRecording` の前にも反映する。`SetRecordingUi` では無効化しない（録音中も切り替え可）。

- [ ] **Step 3: ビルドとテスト**

Run: `dotnet build src/WebMeetingRecorder -c Release` と `dotnet test tests/WebMeetingRecorder.Tests`
Expected: 警告・エラーなし、テスト全件 PASS

- [ ] **Step 4: 実機確認（ユーザーと）**

`dotnet run --project src/WebMeetingRecorder` で起動し、次を確認する。
- 小さめの声で話したとき、ON では「自分レベル」が OFF より上がる。
- 無音のときはメーターがほぼ動かない。
- 録音中に ON/OFF してもエラーにならない。
- 保存したファイルを聞いて、相手と自分の大きさがそろっている。

- [ ] **Step 5: README を更新してコミット**

```bash
git add src README.md
git commit -m "録音に音量自動調整（ON/OFF 切替）を組み込む"
```

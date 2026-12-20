# note 記事と main 整備 実装計画

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 記事から来た人がすぐ使える main ブランチとリリースを整え、エンジニア向けの note 記事の下書きを作る。

**Architecture:** 次の 3 段階で進める。
1. リポジトリ内の文書を整える（LICENSE、README、スクリーンショット、計画書の数値）。
2. main ブランチとリリース v1.1.0 を作る。
3. リポジトリ外に記事の下書きと画像を作る。

コードの変更はない。

**Tech Stack:** git / gh CLI、.NET 8 SDK（publish）、PowerShell（スクリーンショット）、Markdown

**Spec:** `docs/superpowers/specs/2026-12-20-note-article-and-main-design.md`

## Global Constraints

- 記事・README・リリースノートは日本語。個人のメールアドレスなど個人情報を載せない（著作権者表記は `hoshinoatsunori-ui`）。
- LICENSE は MIT、年 2026。
- 記事の置き場所: `D:\Users\hoshi\Documents\note記事\`（リポジトリ外）。main には入れない。
- 現ブランチ `claude/sleepy-clarke-b39be8` は削除しない。
- `dotnet` は `C:\Program Files\dotnet\dotnet.exe`。

## Review Focus

- README のダウンロードリンク → 実在するリリース URL を指すこと（Task 2 で `gh release view` を確認）。
- スクリーンショットに個人情報（デバイス名以外のユーザー名やパス）が写り込んでいないこと → 撮影後に画像を目視で確認する（Task 1）。
- 記事に載せる数値（-50〜-65 dBFS、+36 dB、-65 dBFS、1 秒、テスト件数 14）が、コードとテストに一致していること（Task 3 で grep 照合）。
- 未署名の exe なので、SmartScreen の警告が出る → README と記事に回避手順を書く（Task 1、Task 3）。

---

### Task 1: リポジトリ内の文書整備

**Files:**
- Create: `LICENSE`
- Create: `docs/images/screenshot.png`
- Modify: `README.md`
- Modify: `docs/superpowers/plans/2026-12-20-auto-level.md`（Global Constraints の値を +36 dB / -65 dBFS / 1 秒に直し、「7 件」の記述に追記する）

- [ ] **Step 1:** `LICENSE` に MIT の全文を書く（`Copyright (c) 2026 hoshinoatsunori-ui`）。
- [ ] **Step 2:** アプリを起動してウィンドウだけを PNG で撮る（PowerShell の `PrintWindow`）。Read で画像を確認し、写り込みを点検する。
- [ ] **Step 3:** README を更新する。
  - 冒頭にスクリーンショットを置く。
  - 「ダウンロード」節を書く: Releases の URL、SmartScreen の「詳細情報 → 実行」。
  - 「音量の自動調整」節を書く: 目標 -20 dBFS、上限 +36 dB、-65 dBFS 未満は上げない、ミックスにもリミッター。
  - 「テスト」節を書く: `dotnet test tests/WebMeetingRecorder.Tests`。
  - 「ライセンス」節を書く（MIT）。
- [ ] **Step 4:** 計画書の古い数値を直す。
- [ ] **Step 5:** 検証する。
  - Run: `dotnet test tests/WebMeetingRecorder.Tests`
  - Expected: 14 件合格
- [ ] **Step 6:** コミットする（`README・LICENSE・スクリーンショットを整備`）。

### Task 2: main ブランチとリリース v1.1.0

**Interfaces:**
- Produces: リリース URL `https://github.com/hoshinoatsunori-ui/webmeeting-recorder/releases/tag/v1.1.0`（Task 3 の記事が参照する）

- [ ] **Step 1:** main を作って push する。
  - `git branch main` → `git push -u origin main`
  - `gh repo edit --default-branch main`
  - ローカルも `git checkout main` にする。
- [ ] **Step 2:** CI が成功するのを待つ。
  - Run: `gh run watch`
  - Expected: success
- [ ] **Step 3:** exe をビルドする（CI と同じ publish コマンド、出力先は `publish/`）。
- [ ] **Step 4:** タグを付けてリリースする。
  - `git tag v1.1.0` → `git push origin v1.1.0`
  - `gh release create v1.1.0 publish/WebMeetingRecorder.exe` に、日本語のリリースノートを付ける（v1.0.0 からの変更点）。
- [ ] **Step 5:** 検証する。
  - Run: `gh release view v1.1.0`
  - Expected: assets に WebMeetingRecorder.exe がある
  - あわせて `gh release download` で、ダウンロードしたものが同じサイズか確かめる。

### Task 3: note 記事の下書き

**Files:**
- Create: `D:\Users\hoshi\Documents\note記事\webmeeting-recorder.md`
- Create: 同フォルダに画像を置く。
  - `01_screenshot.png`（Task 1 の画像のコピー）
  - 実測レベル表は記事の中に Markdown の表として書く。

- [ ] **Step 1:** 素材を集める。
  - 最初のコミット（48225cc）の中身（主要な工夫点）を読む。
  - AutoGain の dB 単位の追従部分のコード片を取り出す。
  - テスト名の一覧を取り出す。
- [ ] **Step 2:** 設計メモの構成 1〜8 に沿って本文を書く。
  - 5,000〜7,000 字。
  - 末尾にリポジトリとリリースへのリンクを置く。
  - note に貼り付けるときの注意を冒頭のコメントに書く（見出しは note で付け直す、など）。
- [ ] **Step 3:** 検証する。
  - 文字数を数える（5,000〜7,000 字）。
  - 記事中の数値をコードと照合する: `grep -n "MaxGainDb\|GateDb\|ReleaseSeconds" src/WebMeetingRecorder/AutoGainSampleProvider.cs`
  - 個人情報がないことを確認する: メールアドレスや `hoshi` を含むパスがないか grep する。

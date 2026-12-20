using System.Text;
using static System.Net.WebUtility;

namespace WebMeetingRecorder;

/// <summary>iPhone の Safari に表示するページ（録音一覧と、準備手順）。</summary>
internal static class PhonePages
{
    public const string OverLimitWarning = "200MB を超えています（NotebookLM に入らない可能性があります）";

    private const string Style = """
        <style>
          body { font-family: -apple-system, "Hiragino Sans", sans-serif; margin: 0; padding: 16px; background: #f6f6f8; color: #222; }
          h1 { font-size: 20px; margin: 0 0 12px; }
          h2 { font-size: 17px; margin: 24px 0 8px; }
          .item { background: #fff; border-radius: 12px; padding: 14px; margin-bottom: 12px; box-shadow: 0 1px 3px rgba(0,0,0,.08); }
          .name { font-weight: 600; word-break: break-all; }
          .meta { color: #666; font-size: 14px; margin: 4px 0 10px; }
          .warn { color: #b00020; font-size: 14px; margin-bottom: 8px; }
          a.btn { display: block; text-align: center; background: #0a84ff; color: #fff; text-decoration: none; padding: 12px; border-radius: 10px; font-size: 17px; }
          .note { font-size: 14px; color: #555; }
          details { background: #fff; border-radius: 12px; padding: 12px 14px; margin-bottom: 16px; }
          ol { padding-left: 22px; } li { margin-bottom: 6px; }
          code { background: #eee; padding: 1px 4px; border-radius: 4px; }
        </style>
        """;

    public static string RenderIndex(IReadOnlyList<SendableRecording> items, string token)
    {
        var sb = new StringBuilder();
        Begin(sb, "会議録音を iPhone に保存");
        sb.Append("<h1>会議録音を iPhone に保存</h1>");
        sb.Append("<details><summary>初めての方へ（iPhone の準備）</summary>")
          .Append("<p class=\"note\">保存先を「このiPhone内 › 会議録音」にしておくと、あとで NotebookLM に渡すのが簡単になります。</p>")
          .Append($"<p><a href=\"/{token}/guide\">準備の手順を見る</a></p></details>");

        if (items.Count == 0)
        {
            sb.Append("<p>送れる録音がありません。PC で MP3 に変換してから、このページを再読み込みしてください。</p>");
        }
        for (int i = 0; i < items.Count; i++)
        {
            var r = items[i];
            sb.Append("<div class=\"item\">")
              .Append($"<div class=\"name\">{HtmlEncode(r.DownloadName)}</div>")
              .Append($"<div class=\"meta\">{r.RecordedAt:yyyy/MM/dd HH:mm} ・ {r.Size / 1_000_000.0:0.0} MB</div>");
            if (r.ExceedsNotebookLmLimit)
                sb.Append($"<div class=\"warn\">{OverLimitWarning}</div>");
            sb.Append($"<a class=\"btn\" href=\"/{token}/f/{r.Id}\">ダウンロード</a></div>");
        }
        sb.Append("<p class=\"note\">ダウンロード後は「ファイル」アプリに保存されます。一覧はページを再読み込みすると更新されます。</p>");
        End(sb);
        return sb.ToString();
    }

    public static string RenderGuide(string token)
    {
        var sb = new StringBuilder();
        Begin(sb, "iPhone の準備");
        sb.Append($"<p><a href=\"/{token}/\">← 録音一覧に戻る</a></p>");
        sb.Append("""
            <h1>iPhone の準備（最初に 1 回だけ）</h1>

            <h2>1. 保存先フォルダを作る</h2>
            <ol>
              <li>「ファイル」アプリ → ブラウズ → 「このiPhone内」に <code>会議録音</code> フォルダを作る</li>
              <li><code>会議録音</code> の中に <code>送信済み</code> フォルダを作る</li>
            </ol>

            <h2>2. Safari のダウンロード先を変える</h2>
            <ol>
              <li>設定 → アプリ → Safari → ダウンロード（iOS 17 以前は 設定 → Safari → ダウンロード）</li>
              <li>「その他...」から「このiPhone内 › 会議録音」を選ぶ</li>
            </ol>

            <h2>3. ショートカット「会議録音を NotebookLM へ」を作る</h2>
            <p class="note">「ショートカット」アプリ → ＋ で、次のアクションを順に追加します。</p>
            <ol>
              <li><b>フォルダの内容を取得</b>：フォルダに <code>会議録音</code> を指定</li>
              <li><b>ファイルをフィルタ</b>：「ファイル拡張子」が <code>mp3</code>（<code>送信済み</code> フォルダを除くため）</li>
              <li><b>リストから選択</b>：「複数を選択」をオン</li>
              <li><b>共有</b>：実行すると共有メニューが出るので NotebookLM を選ぶ</li>
              <li><b>ファイルを移動</b>：移動先に <code>会議録音/送信済み</code> を指定</li>
            </ol>
            <p class="note">共有メニューに NotebookLM が出ない場合は、NotebookLM アプリでノートブックを開き「ソースを追加 → ファイル」から <code>会議録音</code> の MP3 を選んでください（その後、ファイルを手動で <code>送信済み</code> へ移動）。</p>

            <h2>4. 未送信を知らせる通知（任意）</h2>
            <ol>
              <li>「ショートカット」アプリ → オートメーション → ＋ → <b>Wi-Fi</b> で、ネットにつながる Wi-Fi（自宅など）を選び「すぐに実行」</li>
              <li>アクション：<b>フォルダの内容を取得</b>（<code>会議録音</code>）→ <b>ファイルをフィルタ</b>（拡張子 <code>mp3</code>）→ <b>カウント</b></li>
              <li><b>if</b>「カウント」が 0 より大きい → <b>通知を表示</b>「未送信の会議録音が［カウント］件あります」</li>
            </ol>

            <h2>使い方</h2>
            <ol>
              <li>PC のアプリで「iPhone に送る」を押し、表示された QR コードを iPhone のカメラで読む</li>
              <li>録音の「ダウンロード」をタップ（<code>会議録音</code> に保存される）</li>
              <li>ネットにつながったら、ショートカット「会議録音を NotebookLM へ」を実行</li>
            </ol>
            """);
        End(sb);
        return sb.ToString();
    }

    private static void Begin(StringBuilder sb, string title) =>
        sb.Append("<!DOCTYPE html><html lang=\"ja\"><head><meta charset=\"utf-8\">")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
          .Append($"<title>{HtmlEncode(title)}</title>").Append(Style).Append("</head><body>");

    private static void End(StringBuilder sb) => sb.Append("</body></html>");
}

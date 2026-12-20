using System.Net;
using QRCoder;

namespace WebMeetingRecorder;

/// <summary>
/// 「iPhone に送る」画面。開いている間だけ LAN 配信サーバーを動かし、URL を QR コードで表示する。
/// </summary>
internal sealed class SendToPhoneForm : Form
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);

    private readonly string folder;
    private readonly Func<IReadOnlySet<string>> excludedPaths;
    private readonly Action<string, bool> setBusy;
    private readonly LanFileServer server;
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 5000 };

    private readonly Label guideLabel = new()
    {
        Text = "iPhone のカメラでこの QR コードを読み取り、録音の「ダウンロード」をタップしてください。\n（PC と iPhone を同じ Wi-Fi に接続してください）",
        AutoSize = true,
        MaximumSize = new Size(420, 0),
    };
    private readonly PictureBox qrBox = new() { Size = new Size(280, 280), SizeMode = PictureBoxSizeMode.Zoom, Anchor = AnchorStyles.None };
    private readonly TextBox urlBox = new() { ReadOnly = true, Dock = DockStyle.Fill };
    private readonly ComboBox ipCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly Label ipLabel = new() { Text = "使う接続:", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label countLabel = new() { AutoSize = true };
    private readonly Label wavLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button convertButton = new() { Text = "MP3 に変換", AutoSize = true };
    private readonly Label statusLabel = new() { Text = "待機中", AutoSize = true, ForeColor = Color.DimGray };

    private bool converting;

    public SendToPhoneForm(string folder, Func<IReadOnlySet<string>> excludedPaths, Action<string, bool> setBusy)
    {
        this.folder = folder;
        this.excludedPaths = excludedPaths;
        this.setBusy = setBusy;
        server = new LanFileServer(() => RecordingCatalog.ListSendable(folder, excludedPaths()));

        Text = "iPhone に送る";
        Font = new Font("Yu Gothic UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(12), Dock = DockStyle.Fill };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Wide(Control c) { layout.Controls.Add(c); layout.SetColumnSpan(c, 2); }

        Wide(guideLabel);
        Wide(qrBox);
        Wide(urlBox);
        layout.Controls.Add(ipLabel);
        layout.Controls.Add(ipCombo);
        Wide(countLabel);
        var wavRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        wavRow.Controls.Add(wavLabel);
        wavRow.Controls.Add(convertButton);
        Wide(wavRow);
        Wide(statusLabel);
        Controls.Add(layout);

        convertButton.Click += async (_, _) => await ConvertMissingAsync();
        ipCombo.SelectedIndexChanged += (_, _) => ShowUrl();
        server.StatusChanged += (_, msg) => BeginInvokeSafe(() => statusLabel.Text = msg);
        refreshTimer.Tick += (_, _) => { RefreshCounts(); CheckIdle(); };
        Load += (_, _) => StartServer();
        FormClosed += (_, _) =>
        {
            refreshTimer.Stop();
            server.Dispose();
            qrBox.Image?.Dispose();
        };
    }

    private void StartServer()
    {
        var ips = NetworkAddress.GetCandidateIPv4();
        if (ips.Count == 0)
        {
            statusLabel.Text = "Wi-Fi（LAN）に接続されていません。接続してから開き直してください。";
            statusLabel.ForeColor = Color.Firebrick;
            qrBox.Visible = urlBox.Visible = ipLabel.Visible = ipCombo.Visible = false;
            RefreshCounts();
            return;
        }

        foreach (var ip in ips) ipCombo.Items.Add(ip);
        ipLabel.Visible = ipCombo.Visible = ips.Count > 1;

        try
        {
            server.Start();
        }
        catch (Exception ex)
        {
            statusLabel.Text = "配信を開始できませんでした: " + ex.Message;
            statusLabel.ForeColor = Color.Firebrick;
            return;
        }

        ipCombo.SelectedIndex = 0; // ShowUrl が呼ばれる
        RefreshCounts();
        refreshTimer.Start();
    }

    private void ShowUrl()
    {
        if (ipCombo.SelectedItem is not IPAddress ip) return;
        string url = server.BuildUrl(ip);
        urlBox.Text = url;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8);
        var old = qrBox.Image;
        qrBox.Image = Image.FromStream(new MemoryStream(png));
        old?.Dispose();
    }

    private void RefreshCounts()
    {
        var excluded = excludedPaths();
        var sendable = RecordingCatalog.ListSendable(folder, excluded);
        int over = sendable.Count(r => r.ExceedsNotebookLmLimit);
        countLabel.Text = $"送れる録音（MP3）: {sendable.Count} 件" + (over > 0 ? $"（うち 200MB 超: {over} 件）" : "");

        int missing = RecordingCatalog.ListWavWithoutMp3(folder, excluded).Count;
        wavLabel.Text = $"MP3 がない録音: {missing} 件";
        convertButton.Enabled = missing > 0 && !converting;
    }

    private void CheckIdle()
    {
        if (DateTime.UtcNow - server.LastActivityUtc < IdleLimit) return;
        refreshTimer.Stop();
        server.Stop();
        qrBox.Visible = false;
        urlBox.Text = "";
        statusLabel.Text = "30 分操作がなかったため停止しました（画面を開き直してください）";
        statusLabel.ForeColor = Color.DimGray;
    }

    private async Task ConvertMissingAsync()
    {
        var targets = RecordingCatalog.ListWavWithoutMp3(folder, excludedPaths());
        if (targets.Count == 0) return;

        converting = true;
        convertButton.Enabled = false;
        var errors = new List<string>();
        for (int i = 0; i < targets.Count; i++)
        {
            string wav = targets[i];
            statusLabel.Text = $"MP3 に変換中... ({i + 1}/{targets.Count}) {Path.GetFileName(wav)}";
            setBusy(wav, true);
            try
            {
                await Task.Run(() => Mp3Converter.Convert(wav));
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(wav)}: {ex.Message}");
            }
            finally
            {
                setBusy(wav, false);
            }
            if (IsDisposed) return;
        }
        converting = false;
        statusLabel.Text = errors.Count == 0 ? "MP3 変換が完了しました。iPhone のページを再読み込みしてください。" : "一部の MP3 変換に失敗しました";
        if (errors.Count > 0)
            MessageBox.Show(this, string.Join("\n", errors), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        RefreshCounts();
    }

    private void BeginInvokeSafe(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch (InvalidOperationException) { /* 閉じる途中 */ }
    }
}

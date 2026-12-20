using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WebMeetingRecorder;

public sealed class MainForm : Form
{
    private sealed record DeviceItem(string Id, string Name, bool IsDefault)
    {
        public override string ToString() => IsDefault ? $"{Name}（既定）" : Name;
    }

    private readonly MMDeviceEnumerator enumerator = new();
    private readonly MeetingRecorder recorder = new();
    private readonly System.Windows.Forms.Timer uiTimer = new() { Interval = 100 };

    private readonly ComboBox renderCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox captureCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly Button refreshButton = new() { Text = "デバイス再読込", AutoSize = true };
    private readonly TrackBar micGainBar = new() { Minimum = 0, Maximum = 300, Value = 100, TickFrequency = 25, Dock = DockStyle.Fill };
    private readonly Label micGainLabel = new() { Text = "100%", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly TextBox folderBox = new() { Dock = DockStyle.Fill };
    private readonly Button browseButton = new() { Text = "参照...", AutoSize = true };
    private readonly CheckBox separateCheck = new() { Text = "相手の声・自分の声を個別ファイルにも保存する", AutoSize = true };
    private readonly CheckBox mp3Check = new() { Text = "停止後に MP3 に変換する（WAV は残す）", AutoSize = true, Checked = true };
    private readonly HashSet<string> busyPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly CheckBox autoLevelCheck = new() { Text = "音量を自動でそろえる（文字起こし向け）", AutoSize = true, Checked = true };
    private readonly ProgressBar systemMeter = new() { Maximum = 100, Dock = DockStyle.Fill, Height = 16 };
    private readonly ProgressBar micMeter = new() { Maximum = 100, Dock = DockStyle.Fill, Height = 16 };
    private readonly Button recordButton = new() { Text = "● 録音開始", Dock = DockStyle.Fill, Height = 48, Font = new Font("Yu Gothic UI", 12f, FontStyle.Bold) };
    private readonly Label elapsedLabel = new() { Text = "00:00:00", AutoSize = true, Font = new Font("Consolas", 16f), Anchor = AnchorStyles.None };
    private readonly Button openFolderButton = new() { Text = "保存フォルダを開く", AutoSize = true };
    private readonly Button sendButton = new() { Text = "iPhone に送る...", AutoSize = true };
    private SendToPhoneForm? sendForm;
    private readonly Label statusLabel = new() { Text = "待機中", AutoSize = true, Dock = DockStyle.Fill };

    private float systemLevel, micLevel;

    public MainForm()
    {
        Text = AppInfo.WindowTitle;
        Font = new Font("Yu Gothic UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(560, 0);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowOnly;

        folderBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WebMeetingRecordings");

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            Padding = new Padding(12),
            AutoSize = true,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        int row = 0;
        void AddRow(string label, Control main, Control? extra = null)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            layout.Controls.Add(main, 1, row);
            if (extra != null) layout.Controls.Add(extra, 2, row);
            row++;
        }
        void AddWide(Control c)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(c, 0, row);
            layout.SetColumnSpan(c, 3);
            row++;
        }

        AddRow("相手の声（出力）:", renderCombo, refreshButton);
        AddRow("自分の声（マイク）:", captureCombo);
        AddRow("マイク音量:", micGainBar, micGainLabel);
        AddRow("保存先:", folderBox, browseButton);
        AddWide(separateCheck);
        AddWide(mp3Check);
        AddWide(autoLevelCheck);
        AddRow("相手レベル:", systemMeter);
        AddRow("自分レベル:", micMeter);
        AddWide(recordButton);
        AddWide(elapsedLabel);
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        buttons.Controls.Add(sendButton);
        buttons.Controls.Add(openFolderButton);
        AddRow("", statusLabel, buttons);

        Controls.Add(layout);

        refreshButton.Click += (_, _) => LoadDevices();
        browseButton.Click += (_, _) => BrowseFolder();
        recordButton.Click += (_, _) => ToggleRecording();
        openFolderButton.Click += (_, _) => OpenFolder();
        sendButton.Click += (_, _) => OpenSendForm();
        micGainBar.ValueChanged += (_, _) =>
        {
            recorder.MicGain = micGainBar.Value / 100f;
            micGainLabel.Text = $"{micGainBar.Value}%";
        };
        autoLevelCheck.CheckedChanged += (_, _) => recorder.AutoLevelEnabled = autoLevelCheck.Checked;
        recorder.Faulted += (_, ex) => BeginInvoke(() =>
        {
            StopRecording();
            MessageBox.Show(this, $"録音中にエラーが発生したため停止しました。\n{ex.Message}\n\n（ヘッドセットが抜けた等の可能性があります。録音済みの部分は保存されています）",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
        uiTimer.Tick += (_, _) => UpdateUi();
        FormClosing += OnFormClosing;

        LoadDevices();
    }

    private void LoadDevices()
    {
        string? prevRender = (renderCombo.SelectedItem as DeviceItem)?.Id;
        string? prevCapture = (captureCombo.SelectedItem as DeviceItem)?.Id;
        Fill(renderCombo, DataFlow.Render, prevRender);
        Fill(captureCombo, DataFlow.Capture, prevCapture);
    }

    private void Fill(ComboBox combo, DataFlow flow, string? preferId)
    {
        combo.Items.Clear();
        // Web会議アプリは「既定の通信デバイス」を使うことが多いので、それを既定として選択する
        string? defaultId = null;
        try { defaultId = enumerator.GetDefaultAudioEndpoint(flow, Role.Communications).ID; } catch { /* 既定デバイスなし */ }

        foreach (var d in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            combo.Items.Add(new DeviceItem(d.ID, d.FriendlyName, d.ID == defaultId));

        var select = combo.Items.Cast<DeviceItem>().FirstOrDefault(i => i.Id == preferId)
                  ?? combo.Items.Cast<DeviceItem>().FirstOrDefault(i => i.IsDefault)
                  ?? combo.Items.Cast<DeviceItem>().FirstOrDefault();
        combo.SelectedItem = select;
    }

    private void BrowseFolder()
    {
        using var dlg = new FolderBrowserDialog { SelectedPath = folderBox.Text, UseDescriptionForTitle = true, Description = "録音ファイルの保存先" };
        if (dlg.ShowDialog(this) == DialogResult.OK) folderBox.Text = dlg.SelectedPath;
    }

    private void OpenSendForm()
    {
        if (sendForm is { IsDisposed: false })
        {
            sendForm.Activate();
            return;
        }
        Directory.CreateDirectory(folderBox.Text);
        sendForm = new SendToPhoneForm(folderBox.Text, GetExcludedPaths, SetBusy);
        sendForm.Show(this);
    }

    private void OpenFolder()
    {
        Directory.CreateDirectory(folderBox.Text);
        Process.Start(new ProcessStartInfo { FileName = folderBox.Text, UseShellExecute = true });
    }

    private void ToggleRecording()
    {
        if (recorder.IsRecording) StopRecording();
        else StartRecording();
    }

    private void StartRecording()
    {
        if (renderCombo.SelectedItem is not DeviceItem render || captureCombo.SelectedItem is not DeviceItem capture)
        {
            MessageBox.Show(this, "出力デバイスと入力デバイスを選択してください。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            Directory.CreateDirectory(folderBox.Text);
            string path = Path.Combine(folderBox.Text, $"会議_{DateTime.Now:yyyyMMdd_HHmmss}.wav");
            recorder.MicGain = micGainBar.Value / 100f;
            recorder.AutoLevelEnabled = autoLevelCheck.Checked;
            recorder.Start(enumerator.GetDevice(render.Id), enumerator.GetDevice(capture.Id), path, separateCheck.Checked);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"録音を開始できませんでした。\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        SetRecordingUi(true);
        statusLabel.Text = "録音中: " + Path.GetFileName(recorder.MixFilePath);
        uiTimer.Start();
    }

    private void StopRecording()
    {
        recorder.Stop();
        uiTimer.Stop();
        systemMeter.Value = 0;
        micMeter.Value = 0;
        SetRecordingUi(false);

        var files = new[] { recorder.MixFilePath, recorder.SystemFilePath, recorder.MicFilePath }
            .Where(f => f != null).Cast<string>().ToList();
        statusLabel.Text = "保存しました: " + Path.GetFileName(recorder.MixFilePath);

        if (mp3Check.Checked && files.Count > 0)
            _ = ConvertToMp3Async(files);
    }

    private async Task ConvertToMp3Async(List<string> wavFiles)
    {
        statusLabel.Text = "MP3 に変換中...";
        recordButton.Enabled = false;
        var errors = new List<string>();
        foreach (var wav in wavFiles) SetBusy(wav, true);
        await Task.Run(() =>
        {
            foreach (var wav in wavFiles)
            {
                try
                {
                    Mp3Converter.Convert(wav);
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(wav)}: {ex.Message}");
                }
            }
        });
        foreach (var wav in wavFiles) SetBusy(wav, false);
        recordButton.Enabled = true;
        if (errors.Count == 0)
        {
            statusLabel.Text = "MP3 変換完了: " + Path.GetFileName(Path.ChangeExtension(wavFiles[0], ".mp3"));
        }
        else
        {
            statusLabel.Text = "MP3 変換に失敗しました（WAV は保存済み）";
            MessageBox.Show(this, "MP3 変換に失敗しました。WAV ファイルは保存されています。\n\n" + string.Join("\n", errors),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>変換中などで、iPhone へ送る一覧から外すファイルを登録・解除する（どのスレッドからでも可）。</summary>
    private void SetBusy(string path, bool busy)
    {
        lock (busyPaths)
        {
            if (busy) busyPaths.Add(Path.GetFullPath(path));
            else busyPaths.Remove(Path.GetFullPath(path));
        }
    }

    /// <summary>iPhone へ送る一覧から外すファイル（録音中・変換中）。サーバーのスレッドから呼ばれる。</summary>
    private IReadOnlySet<string> GetExcludedPaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (busyPaths) set.UnionWith(busyPaths);
        if (recorder.IsRecording)
        {
            foreach (var p in new[] { recorder.MixFilePath, recorder.SystemFilePath, recorder.MicFilePath })
                if (p != null) set.Add(Path.GetFullPath(p));
        }
        return set;
    }

    private void SetRecordingUi(bool recording)
    {
        recordButton.Text = recording ? "■ 録音停止" : "● 録音開始";
        recordButton.BackColor = recording ? Color.MistyRose : SystemColors.Control;
        renderCombo.Enabled = captureCombo.Enabled = refreshButton.Enabled = !recording;
        folderBox.Enabled = browseButton.Enabled = separateCheck.Enabled = !recording;
        sendButton.Enabled = !recording;
    }

    private void UpdateUi()
    {
        elapsedLabel.Text = recorder.Elapsed.ToString(@"hh\:mm\:ss");
        // ピークを緩やかに減衰させて表示
        systemLevel = Math.Max(recorder.TakeSystemPeak(), systemLevel * 0.8f);
        micLevel = Math.Max(recorder.TakeMicPeak(), micLevel * 0.8f);
        systemMeter.Value = ToMeter(systemLevel);
        micMeter.Value = ToMeter(micLevel);
    }

    /// <summary>振幅を dB (-60～0) に変換してメーター値 (0～100) にする。</summary>
    private static int ToMeter(float peak)
    {
        if (peak <= 0.001f) return 0;
        double db = 20 * Math.Log10(Math.Min(peak, 1f));
        return (int)Math.Clamp((db + 60) / 60 * 100, 0, 100);
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (recorder.IsRecording)
        {
            var r = MessageBox.Show(this, "録音中です。停止して終了しますか？", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) { e.Cancel = true; return; }
        }
        recorder.Dispose();
        enumerator.Dispose();
    }
}

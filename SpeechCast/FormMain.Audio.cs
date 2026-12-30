// Audio mode controls, 2026-10-19. GPLv2.
using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SpeechCastMe
{
    public partial class FormMain
    {
        private readonly NotificationSoundPlayer notificationPlayer = new NotificationSoundPlayer();
        private readonly Random notificationRandom = new Random();
        private ToolStripComboBox audioModeSelector;
        private bool syncingAudioMode;
        private DateTime audioMessageUntil;
        // 読み上げ速度スライダー＋直接入力ボックス（ボイス行の下の調整行）。
        private ToolStripLabel toolStripLabelRate, toolStripLabelGap;
        private Controls.ToolStripTrackBar toolStripTrackBarRate, toolStripTrackBarGap;
        private ToolStripTextBox toolStripTrackBarRateBox, toolStripTrackBarGapBox;
        private bool syncingRateSlider, syncingGapSlider;
        // In AudioNotificationMode order.
        internal static readonly object[] AudioModeNames = { "読み上げ", "着信音", "無音", "読み上げ＋着信音" };

        private bool AudioSpeaks { get { return UserConfig.AudioMode == AudioNotificationMode.Speech || UserConfig.AudioMode == AudioNotificationMode.SpeechAndSound; } }
        private bool AudioRings { get { return UserConfig.AudioMode == AudioNotificationMode.Sound || UserConfig.AudioMode == AudioNotificationMode.SpeechAndSound; } }
        // 読み上げ＋着信音: the reading waits until the sound has finished.
        private bool WaitingForSound { get { return UserConfig != null && UserConfig.AudioMode == AudioNotificationMode.SpeechAndSound && notificationPlayer.IsBusy; } }

        private void ShowAudioMessage(string message)
        {
            audioMessageUntil = DateTime.UtcNow.AddSeconds(8);
            toolStripStatusLabelCommunication.Text = message;
            toolStripStatusLabelCommunication.ToolTipText = message;
        }

        private void InitializeAudioUi()
        {
            foreach (var item in new ToolStripItem[] { toolStripButtonSpeech, toolStripButtonPlaySoundNewResponse, toolStripButtonClickSound })
                myToolStripVoice.Items.Remove(item);
            audioModeSelector = new ToolStripComboBox { Name = "audioModeSelector", DropDownStyle = ComboBoxStyle.DropDownList,
                AutoSize = false, Width = 112, ToolTipText = "通知方法：読み上げ / 着信音 / 無音 / 読み上げ＋着信音（鳴り終わってから読む）" };
            audioModeSelector.Items.AddRange(AudioModeNames);
            myToolStripVoice.Items.Insert(0, audioModeSelector);
            audioModeSelector.SelectedIndexChanged += delegate {
                if (syncingAudioMode || UserConfig == null || audioModeSelector.SelectedIndex < 0) return;
                UserConfig.AudioMode = (AudioNotificationMode)audioModeSelector.SelectedIndex;
                notificationPlayer.Stop();
                SyncAudioModeUi();
                if (AudioRings && !UserConfig.NewResponseSoundFilePathes.Any(File.Exists))
                    ShowAudioMessage("設定 → 着信音 で音声ファイルを登録してください");
            };
            notificationPlayer.Failed += message => { ShowAudioMessage("着信音：" + message); AddLog("Notification: {0}", message); };
            // Suppress the embedded browser's navigation click regardless of legacy settings.
            CoInternetSetFeatureEnabled(FEATURE_DISABLE_NAVIGATION_SOUNDS, SET_FEATURE_ON_PROCESS, true);
        }

        // スライダー → 設定（およびその逆）: ツールバーと設定ダイアログは同じ SpeakingRate を編集する。
        private void SyncRateFromSlider()
        {
            if (syncingRateSlider || UserConfig == null || toolStripTrackBarRate == null) return;
            UserConfig.SpeakingRate = toolStripTrackBarRate.Value;
            toolStripTrackBarRateBox.Text = SpeechEngine.BouyomiSpeedPercent(UserConfig.SpeakingRate) + "%";
            synthesizer.Rate = UserConfig.SpeakingRate;
        }

        internal void SyncRateSlider()
        {
            if (UserConfig == null || toolStripTrackBarRate == null) return;
            syncingRateSlider = true;
            try { toolStripTrackBarRate.Value = Math.Max(-10, Math.Min(10, UserConfig.SpeakingRate)); }
            finally { syncingRateSlider = false; }
            toolStripTrackBarRateBox.Text = SpeechEngine.BouyomiSpeedPercent(UserConfig.SpeakingRate) + "%";
        }

        // 直接入力: パーセントを -10..10 の速度目盛の最も近い段階へ丸める。
        internal void CommitRateBox()
        {
            if (UserConfig == null || toolStripTrackBarRateBox == null) return;
            int percent;
            if (!int.TryParse(toolStripTrackBarRateBox.Text.Replace("%", "").Trim(), out percent)) { SyncRateSlider(); return; }
            percent = Math.Max(50, Math.Min(300, percent));
            int rate = (int)Math.Round(10.0 * Math.Log(percent / 100.0) / Math.Log(3.0));
            rate = Math.Max(-10, Math.Min(10, rate));
            UserConfig.SpeakingRate = rate;
            synthesizer.Rate = rate;
            syncingRateSlider = true;
            try { toolStripTrackBarRate.Value = rate; }
            finally { syncingRateSlider = false; }
            toolStripTrackBarRateBox.Text = SpeechEngine.BouyomiSpeedPercent(rate) + "%";
        }

        // スライダー（0..100＝0..10秒）→ SpeakingInvervalMillsec（100ms刻み）。
        private void SyncGapFromSlider()
        {
            if (syncingGapSlider || UserConfig == null || toolStripTrackBarGap == null) return;
            UserConfig.SpeakingInvervalMillsec = toolStripTrackBarGap.Value * 100;
            toolStripTrackBarGapBox.Text = GapSecondsText(UserConfig.SpeakingInvervalMillsec);
        }

        internal void SyncGapSlider()
        {
            if (UserConfig == null || toolStripTrackBarGap == null) return;
            syncingGapSlider = true;
            try { toolStripTrackBarGap.Value = Math.Max(0, Math.Min(100, UserConfig.SpeakingInvervalMillsec / 100)); }
            finally { syncingGapSlider = false; }
            toolStripTrackBarGapBox.Text = GapSecondsText(UserConfig.SpeakingInvervalMillsec);
        }

        // 直接入力: 秒（0..100）→ ミリ秒。スライダーは 10 秒まで映すが設定は 100 秒まで保持する。
        internal void CommitGapBox()
        {
            if (UserConfig == null || toolStripTrackBarGapBox == null) return;
            double seconds;
            if (!double.TryParse(toolStripTrackBarGapBox.Text.Replace("秒", "").Trim(), out seconds)) { SyncGapSlider(); return; }
            seconds = Math.Max(0, Math.Min(100, seconds));
            int millisecond = (int)Math.Round(seconds * 1000);
            UserConfig.SpeakingInvervalMillsec = millisecond;
            syncingGapSlider = true;
            try { toolStripTrackBarGap.Value = Math.Max(0, Math.Min(100, millisecond / 100)); }
            finally { syncingGapSlider = false; }
            toolStripTrackBarGapBox.Text = GapSecondsText(millisecond);
        }

        internal static string GapSecondsText(int millisecond)
        {
            return (millisecond / 1000.0).ToString("0.0") + "秒";
        }

        internal void SyncAudioModeUi()
        {
            if (UserConfig == null || audioModeSelector == null) return;
            syncingAudioMode = true;
            audioModeSelector.SelectedIndex = (int)UserConfig.AudioMode;
            syncingAudioMode = false;
            bool speech = AudioSpeaks;
            bool sound = AudioRings;
            toolStripComboBoxSelectVoice.Enabled = speech;
            toolStripTextBoxVoiceVolume.Enabled = toolStripTrackBarVoiceVolume.Enabled = speech;
            toolStripTextBoxPlayVolume.Enabled = toolStripTrackBarPlayVolume.Enabled = sound;
            toolStripButtonSpeech.Checked = speech;
            toolStripButtonPlaySoundNewResponse.Checked = sound;
            synthesizer.Volume = speech ? UserConfig.SpeakingVolume : 0;
        }

        // Notify once per successful update containing new replies. Initial history,
        // manual replays and updates without new replies do not produce a sound.
        private void NotifyNewResponses(bool next, int previousCount, int currentCount)
        {
            if (!next || currentCount <= previousCount || !AudioRings || IsDesignPreview) return;
            if (notificationPlayer.IsBusy) return;
            var files = UserConfig.NewResponseSoundFilePathes.Where(File.Exists).ToArray();
            if (files.Length == 0)
            {
                ShowAudioMessage("着信音：設定で有効な音声ファイルを登録してください");
                return;
            }
            notificationPlayer.Play(files[notificationRandom.Next(files.Length)], UserConfig.PlayVolume);
        }

    }
}

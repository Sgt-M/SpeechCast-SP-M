// Speech backends behind one synthesizer-like surface, 2026-10-19. GPLv2.
// - SAPI 5 voices (System.Speech): the original behaviour, e.g. Haruka Desktop.
// - Windows 10+ built-in voices (Ayumi, Ichiro, ...), rendered to WAV.
// - A running VOICEVOX / AivisSpeech engine on this PC, found automatically.
// - 棒読みちゃん (IrodoriReader): HTTP /talk hands the text to the reader, which
//   plays it with its own voice; /status tells us when the queue drains again.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media;

namespace SpeechCastMe
{
    public sealed class SpeechProgressArgs : EventArgs
    {
        public int CharacterPosition { get; internal set; }
        public int CharacterCount { get; internal set; }
    }

    public sealed class SpeechCompletedArgs : EventArgs
    {
        public bool Cancelled { get; internal set; }
    }

    public sealed class SpeechEngine : IDisposable
    {
        private enum Kind { Sapi, OneCore, Engine, Bouyomi, BouyomiTcp }

        private sealed class Voice
        {
            public Kind Kind;
            public string Id;
            public string Url;
            public int Style;
            public int Port;
        }

        // Label and base URL of the local engines probed for voices.
        public static readonly List<KeyValuePair<string, string>> EngineEndpoints = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("VOICEVOX", "http://127.0.0.1:50021"),
            new KeyValuePair<string, string>("AivisSpeech", "http://127.0.0.1:10101"),
        };

        // 棒読みちゃん (IrodoriReader) の HTTP 受付。テストで差し替える。
        public static string BouyomiEndpoint = "http://127.0.0.1:50080";

        // 本来の棒読みちゃんの Socket 連携（既定 50001）。IrodoriReader の HTTP が
        // 無いときこちらを見る。テストで差し替える。
        public static int BouyomiTcpPort = 50001;

        /// <summary>発見の失敗理由などの診断出力（null で無音）。メイン窓のログへ繋ぐ。</summary>
        public static Action<string> DiscoverLog;

        private static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private static readonly HttpClient probe = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };

        private readonly SpeechSynthesizer sapi = new SpeechSynthesizer();
        private readonly System.Windows.Threading.Dispatcher owner = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        private readonly Dictionary<string, Voice> voices = new Dictionary<string, Voice>();
        private readonly List<string> names = new List<string>();
        private readonly Queue<string> pending = new Queue<string>();
        private readonly System.Windows.Forms.Timer progressTimer = new System.Windows.Forms.Timer { Interval = 50 };
        // Never let a stuck player stop the reading queue.
        private readonly System.Windows.Forms.Timer watchdog = new System.Windows.Forms.Timer();
        private Voice current;
        private MediaPlayer player;
        private string playingFile, playingText;
        private DateTime playStart;
        private double playMilliseconds;
        private int generation, volume = 100, rate;
        private bool busy, sapiActive;

        public event EventHandler<SpeechProgressArgs> SpeakProgress;
        public event EventHandler<SpeechCompletedArgs> SpeakCompleted;
        /// <summary>音声エンジンに失敗してWindowsの音声に切り替えたときの通知</summary>
        public event Action<string> Failed;

        public SpeechEngine()
        {
            sapi.SpeakProgress += (s, e) => { if (sapiActive) RaiseProgress(e.CharacterPosition, e.CharacterCount); };
            sapi.SpeakCompleted += (s, e) => { sapiActive = sapi.State == SynthesizerState.Speaking; Raise(e.Cancelled); };
            progressTimer.Tick += delegate { ReportPlaybackProgress(); };
            watchdog.Tick += delegate {
                if (player == null) { watchdog.Stop(); return; }
                if (Failed != null) Failed("音声の再生が応答しないため、次へ進みます。");
                Finish(false);
            };
            foreach (InstalledVoice voice in sapi.GetInstalledVoices())
                if (voice.Enabled) Add(voice.VoiceInfo.Name, new Voice { Kind = Kind.Sapi, Id = voice.VoiceInfo.Name });
            try
            {
                foreach (var voice in OneCoreVoices.List())
                    // Haruka exists in both; keep the SAPI "Desktop" entry users already have.
                    if (!voices.ContainsKey(voice.Key) && !voices.ContainsKey(voice.Key + " Desktop"))
                        Add(voice.Key, new Voice { Kind = Kind.OneCore, Id = voice.Value });
            }
            catch (Exception) { } // Windows 7/8: SAPI voices only.
        }

        public IList<string> VoiceNames { get { return names.AsReadOnly(); } }
        public string CurrentVoiceName { get; private set; }

        public int Volume
        {
            get { return volume; }
            set
            {
                volume = Math.Max(0, Math.Min(100, value));
                sapi.Volume = volume;
                if (player != null) player.Volume = volume / 100.0;
            }
        }

        // SAPI scale -10..10; other engines map it to a speed multiplier.
        public int Rate
        {
            get { return rate; }
            set { rate = Math.Max(-10, Math.Min(10, value)); sapi.Rate = rate; }
        }

        public SynthesizerState State
        {
            get { return busy || pending.Count > 0 || (sapiActive && sapi.State == SynthesizerState.Speaking) ? SynthesizerState.Speaking : SynthesizerState.Ready; }
        }

        public static bool IsEngineVoiceName(string name)
        {
            return name != null && (name.StartsWith("棒読みちゃん", StringComparison.Ordinal) ||
                EngineEndpoints.Any(e => name.StartsWith(e.Key + ":", StringComparison.Ordinal)));
        }

        public bool SelectVoice(string name)
        {
            Voice voice;
            if (name == null || !voices.TryGetValue(name, out voice)) return false;
            if (voice.Kind == Kind.Sapi) sapi.SelectVoice(voice.Id);
            current = voice;
            CurrentVoiceName = name;
            return true;
        }

        /// <summary>
        /// 起動中のVOICEVOX等から声の一覧を取り直す。一覧が変わったらtrue。
        /// </summary>
        public async Task<bool> RefreshEngineVoicesAsync()
        {
            var found = new List<KeyValuePair<string, Voice>>();
            foreach (var endpoint in EngineEndpoints.ToArray())
            {
                try
                {
                    string json = await probe.GetStringAsync(endpoint.Value + "/speakers");
                    var speakers = new JavaScriptSerializer().Deserialize<List<Dictionary<string, object>>>(json);
                    foreach (var speaker in speakers ?? new List<Dictionary<string, object>>())
                    {
                        var styles = speaker.ContainsKey("styles") ? speaker["styles"] as System.Collections.ArrayList : null;
                        if (styles == null) continue;
                        foreach (Dictionary<string, object> style in styles)
                        {
                            if (style.ContainsKey("type") && style["type"] as string != null && (string)style["type"] != "talk") continue;
                            string label = endpoint.Key + ":" + speaker["name"] + "（" + style["name"] + "）";
                            found.Add(new KeyValuePair<string, Voice>(label, new Voice { Kind = Kind.Engine, Url = endpoint.Value, Style = Convert.ToInt32(style["id"]) }));
                        }
                    }
                }
                catch (Exception) { } // Not running, or not a compatible engine.
            }
            bool bouyomiRunning = false;
            try { bouyomiRunning = (await probe.GetStringAsync(BouyomiEndpoint + "/status")).Contains("\"state\""); }
            catch (Exception ex) { if (DiscoverLog != null) DiscoverLog("棒読みちゃん: " + ex.Message); }
            if (DiscoverLog != null && bouyomiRunning) DiscoverLog("棒読みちゃん: 検出");
            if (bouyomiRunning)
                found.Add(new KeyValuePair<string, Voice>("棒読みちゃん: IrodoriReader", new Voice { Kind = Kind.Bouyomi, Url = BouyomiEndpoint }));
            else if (TcpBouyomiAlive())
            {
                // 本来の棒読みちゃん: Socket 連携（50001）がGetTaskCountに答えれば在る。
                found.Add(new KeyValuePair<string, Voice>("棒読みちゃん", new Voice { Kind = Kind.BouyomiTcp, Port = BouyomiTcpPort }));
                if (DiscoverLog != null) DiscoverLog("棒読みちゃん: 検出（Socket " + BouyomiTcpPort + "）");
            }
            var before = names.Where(n => voices[n].Kind == Kind.Engine || voices[n].Kind == Kind.Bouyomi || voices[n].Kind == Kind.BouyomiTcp).ToList();
            if (before.SequenceEqual(found.Select(f => f.Key))) return false;
            foreach (string name in before) { voices.Remove(name); names.Remove(name); }
            foreach (var voice in found) if (!voices.ContainsKey(voice.Key)) Add(voice.Key, voice.Value);
            if (current != null && (current.Kind == Kind.Engine || current.Kind == Kind.Bouyomi || current.Kind == Kind.BouyomiTcp) && !voices.ContainsKey(CurrentVoiceName)) current = null;
            return true;
        }

        public void SpeakAsync(string text)
        {
            if (current == null || current.Kind == Kind.Sapi) { SpeakWithSapi(text); return; }
            pending.Enqueue(text ?? "");
            if (!busy) StartNext();
        }

        public void SpeakAsyncCancelAll()
        {
            Voice cancelledVoice = current;
            generation++;
            pending.Clear();
            sapi.SpeakAsyncCancelAll();
            if (busy && cancelledVoice != null && cancelledVoice.Kind == Kind.Bouyomi)
                _ = Task.Run(async delegate { try { await http.GetAsync(cancelledVoice.Url + "/stop"); } catch (Exception) { } });
            if (busy && cancelledVoice != null && cancelledVoice.Kind == Kind.BouyomiTcp)
            {
                int port = cancelledVoice.Port;
                _ = Task.Run(delegate { try { TcpSend(port, new byte[] { 0x40, 0x00 }); } catch (Exception) { } }); // 0x0040 残りタスク全消去
            }
            if (busy) Finish(true);
        }

        private void SpeakWithSapi(string text)
        {
            sapiActive = true;
            sapi.SpeakAsync(text ?? "");
        }

        private async void StartNext()
        {
            if (pending.Count == 0) return;
            busy = true;
            string text = pending.Dequeue();
            int started = generation;
            Voice voice = current;
            double speed = Math.Pow(3.0, rate / 10.0);
            byte[] wav = null;
            Exception error = null;
            try
            {
                if (voice == null || voice.Kind == Kind.Sapi) throw new InvalidOperationException("音声が選択されていません。");
                if (voice.Kind == Kind.Bouyomi)
                {
                    // 棒読みちゃん側で再生する。ここではqueuingだけで、完了は /status 待ちで知る。
                    // 速度: rate 0 = 相手の既定 (-1 を送らない)、それ以外はパーセントで上書き。
                    string speedQuery = rate == 0 ? "" : "&speed=" + BouyomiSpeedPercent(rate);
                    using (var response = await http.GetAsync(voice.Url + "/talk?text=" + Uri.EscapeDataString(text) + speedQuery))
                        response.EnsureSuccessStatusCode();
                    wav = null;
                }
                else if (voice.Kind == Kind.BouyomiTcp)
                {
                    // 本来の棒読みちゃん: Socket 連携へ15バイトヘッダ＋UTF-8本文を送る。
                    int port = voice.Port;
                    string payload = text;
                    short tcpSpeed = rate == 0 ? (short)-1 : (short)BouyomiSpeedPercent(rate);
                    await Task.Run(() => TcpTalk(port, payload, tcpSpeed)).ConfigureAwait(false);
                    wav = null;
                }
                else
                    wav = voice.Kind == Kind.OneCore
                        ? await OneCoreVoices.SynthesizeAsync(voice.Id, text, speed).ConfigureAwait(false)
                        : await SynthesizeWithEngineAsync(voice, text, speed).ConfigureAwait(false);
            }
            catch (Exception ex) { error = ex; }
            // Synthesis runs off the UI thread; playback (MediaPlayer is bound to its
            // creating thread), events and the SAPI fallback return to the owner thread.
            owner.BeginInvoke(new Action(delegate {
                if (started != generation) return;
                if (error == null)
                {
                    if (voice != null && voice.Kind == Kind.Bouyomi) { playingText = text; WaitBouyomi(voice, text, started); return; }
                    if (voice != null && voice.Kind == Kind.BouyomiTcp) { playingText = text; WaitBouyomiTcp(voice.Port, text, started); return; }
                    Play(wav, text); return;
                }
                busy = false;
                if (Failed != null) Failed((voice != null && voice.Kind == Kind.Engine ? "音声エンジンに接続できません" : voice != null && (voice.Kind == Kind.Bouyomi || voice.Kind == Kind.BouyomiTcp) ? "棒読みちゃんに接続できません" : "音声を作成できません") + "（" + error.Message + "）。Windowsの音声で読み上げます。");
                SpeakWithSapi(text);
            }));
        }

        private static async Task<byte[]> SynthesizeWithEngineAsync(Voice voice, string text, double speed)
        {
            string query;
            using (var response = await http.PostAsync(voice.Url + "/audio_query?speaker=" + voice.Style + "&text=" + Uri.EscapeDataString(text), new StringContent("")))
            {
                response.EnsureSuccessStatusCode();
                query = await response.Content.ReadAsStringAsync();
            }
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var data = serializer.Deserialize<Dictionary<string, object>>(query);
            data["speedScale"] = Math.Max(0.5, Math.Min(2.0, speed));
            using (var body = new StringContent(serializer.Serialize(data), Encoding.UTF8, "application/json"))
            using (var response = await http.PostAsync(voice.Url + "/synthesis?speaker=" + voice.Style, body))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsByteArrayAsync();
            }
        }

        // 棒読みちゃんは /talk で受け取ったら自分で読み上げる。完了は /status が
        // Idle + キュー空 を報告するまで待つ（キャンセルは generation で打ち切る）。
        private async void WaitBouyomi(Voice voice, string text, int started)
        {
            DateTime sent = DateTime.UtcNow;
            DateTime deadline = sent.AddMinutes(10);
            int misses = 0;
            while (DateTime.UtcNow < deadline)
            {
                if (started != generation) return;
                bool done = false;
                try
                {
                    string json = await probe.GetStringAsync(voice.Url + "/status");
                    var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                    object state, queue;
                    done = data != null
                        && data.TryGetValue("state", out state) && (string)state == "Idle"
                        && data.TryGetValue("queue_count", out queue) && Convert.ToInt32(queue) == 0
                        && (DateTime.UtcNow - sent).TotalMilliseconds >= 400; // 合成より速い完了の誤検知防止
                    misses = 0;
                }
                catch (Exception) { if (++misses >= 5) done = true; }
                if (done) break;
                await Task.Delay(200);
            }
            owner.BeginInvoke(new Action(delegate { if (started != generation) return; Finish(false); }));
        }

        // 本来の棒読みちゃんは GetTaskCount(0x0130) と GetNowPlaying(0x0120) で
        // 残りタスクと発声中を返す。両方0になるまで待つ（IrodoriReader の /status 相当）。
        private async void WaitBouyomiTcp(int port, string text, int started)
        {
            DateTime sent = DateTime.UtcNow;
            DateTime deadline = sent.AddMinutes(10);
            int misses = 0;
            while (DateTime.UtcNow < deadline)
            {
                if (started != generation) return;
                bool done = false;
                try
                {
                    int tasks = TcpQuery(port, 0x0130);
                    int playing = TcpQuery(port, 0x0120);
                    done = tasks == 0 && playing == 0 && (DateTime.UtcNow - sent).TotalMilliseconds >= 400;
                    misses = 0;
                }
                catch (Exception) { if (++misses >= 5) done = true; }
                if (done) break;
                await Task.Delay(200);
            }
            owner.BeginInvoke(new Action(delegate { if (started != generation) return; Finish(false); }));
        }

        private static bool TcpBouyomiAlive()
        {
            try { return TcpQuery(BouyomiTcpPort, 0x0130) >= 0; }
            catch (Exception) { return false; }
        }

        // 棒読みちゃんの読み上げ速度はパーセント（-1 = 相手の既定）。
        // 内の速度 scale（-10..10、SAPI 相当）を Math.Pow(3, rate/10) でパーセントへ写す。
        internal static int BouyomiSpeedPercent(int rate)
        {
            double percent = 100.0 * Math.Pow(3.0, rate / 10.0);
            return Math.Max(50, Math.Min(300, (int)Math.Round(percent)));
        }

        private static void TcpTalk(int port, string text, short speed)
        {
            byte[] body = Encoding.UTF8.GetBytes(text ?? "");
            using (var client = new System.Net.Sockets.TcpClient())
            {
                client.SendTimeout = 2000;
                client.ReceiveTimeout = 2000;
                client.Connect("127.0.0.1", port);
                using (var stream = client.GetStream())
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write((short)0x0001);   // コマンド: 読み上げ
                    writer.Write(speed);            // 速度: -1 = 棒読みちゃん側の設定
                    writer.Write((short)-1);       // 音程: 同上
                    writer.Write((short)-1);       // 音量: 同上
                    writer.Write((short)0);        // 声質: 同上
                    writer.Write((byte)0);         // 文字コード: UTF-8
                    writer.Write(body.Length);
                    writer.Write(body);
                }
            }
        }

        private static void TcpSend(int port, byte[] header)
        {
            using (var client = new System.Net.Sockets.TcpClient())
            {
                client.SendTimeout = 2000;
                client.ReceiveTimeout = 2000;
                client.Connect("127.0.0.1", port);
                using (var stream = client.GetStream())
                    stream.Write(header, 0, header.Length);
            }
        }

        // 2バイトコマンドを送り、応答（0x0130=4バイトのタスク数、それ=1バイトの状態）を読む。
        private static int TcpQuery(int port, int cmd)
        {
            using (var client = new System.Net.Sockets.TcpClient())
            {
                client.SendTimeout = 2000;
                client.ReceiveTimeout = 2000;
                client.Connect("127.0.0.1", port);
                using (var stream = client.GetStream())
                {
                    stream.Write(new byte[] { (byte)(cmd & 0xFF), (byte)((cmd >> 8) & 0xFF) }, 0, 2);
                    int size = cmd == 0x0130 ? 4 : 1;
                    var buffer = new byte[size];
                    int read = 0;
                    while (read < size)
                    {
                        int got = stream.Read(buffer, read, size - read);
                        if (got <= 0) break;
                        read += got;
                    }
                    return cmd == 0x0130 ? BitConverter.ToInt32(buffer, 0) : buffer[0];
                }
            }
        }

        private void Play(byte[] wav, string text)
        {
            string directory = Path.Combine(Path.GetTempPath(), "SpeechCastSP");
            Directory.CreateDirectory(directory);
            playingFile = Path.Combine(directory, "voice-" + Guid.NewGuid().ToString("N") + ".wav");
            File.WriteAllBytes(playingFile, wav);
            playingText = text;
            playMilliseconds = EstimateWavMilliseconds(wav);
            player = new MediaPlayer { Volume = volume / 100.0 };
            player.MediaOpened += OnOpened;
            player.MediaEnded += OnEnded;
            player.MediaFailed += OnFailed;
            watchdog.Interval = 10000;
            watchdog.Start();
            player.Open(new Uri(playingFile));
        }

        private void OnOpened(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, player)) return;
            if (player.NaturalDuration.HasTimeSpan) playMilliseconds = player.NaturalDuration.TimeSpan.TotalMilliseconds;
            playStart = DateTime.UtcNow;
            watchdog.Stop();
            watchdog.Interval = (int)Math.Min(int.MaxValue, Math.Max(1000, playMilliseconds) + 5000);
            watchdog.Start();
            player.Play();
            progressTimer.Start();
            ReportPlaybackProgress();
        }

        private void OnEnded(object sender, EventArgs e) { if (ReferenceEquals(sender, player)) Finish(false); }

        private void OnFailed(object sender, ExceptionEventArgs e)
        {
            if (!ReferenceEquals(sender, player)) return;
            if (Failed != null) Failed("音声を再生できません（" + e.ErrorException.Message + "）。");
            Finish(false);
        }

        // WAV playback has no word events; advance the caption with elapsed time.
        private void ReportPlaybackProgress()
        {
            if (player == null || playingText == null) return;
            double elapsed = (DateTime.UtcNow - playStart).TotalMilliseconds;
            int position = playMilliseconds <= 0 ? playingText.Length : (int)Math.Min(playingText.Length, Math.Ceiling(playingText.Length * elapsed / playMilliseconds));
            RaiseProgress(position, 0);
        }

        private void Finish(bool cancelled)
        {
            progressTimer.Stop();
            watchdog.Stop();
            if (player != null)
            {
                if (!cancelled && playingText != null) RaiseProgress(playingText.Length, 0);
                player.MediaOpened -= OnOpened;
                player.MediaEnded -= OnEnded;
                player.MediaFailed -= OnFailed;
                player.Close();
                player = null;
            }
            if (playingFile != null)
            {
                try { File.Delete(playingFile); } catch (Exception) { }
                playingFile = null;
            }
            playingText = null;
            busy = false;
            Raise(cancelled);
            if (!busy && pending.Count > 0) StartNext();
        }

        private static double EstimateWavMilliseconds(byte[] wav)
        {
            // RIFF header: byte rate at offset 28; data size approximated by file length.
            if (wav == null || wav.Length < 44) return 0;
            int byteRate = BitConverter.ToInt32(wav, 28);
            return byteRate > 0 ? (wav.Length - 44) * 1000.0 / byteRate : 0;
        }

        private void Add(string name, Voice voice)
        {
            voices[name] = voice;
            names.Add(name);
        }

        private void RaiseProgress(int position, int count)
        {
            if (SpeakProgress != null) SpeakProgress(this, new SpeechProgressArgs { CharacterPosition = position, CharacterCount = count });
        }

        private void Raise(bool cancelled)
        {
            if (SpeakCompleted != null) SpeakCompleted(this, new SpeechCompletedArgs { Cancelled = cancelled });
        }

        public void Dispose()
        {
            SpeakAsyncCancelAll();
            progressTimer.Dispose();
            watchdog.Dispose();
            sapi.Dispose();
        }
    }
}

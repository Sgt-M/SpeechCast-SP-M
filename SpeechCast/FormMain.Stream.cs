// Stream comments window, opened next to the main window, 2026-10-19. GPLv2.
// The main window stays usable; the overlay's hover bar can close, move and resize it.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace SpeechCastMe
{
    public partial class FormMain
    {
        private FormStreamOverlay streamOverlay;
        private ToolStripButton streamButton;
        private OverlayHoverBar streamBar;
        private ToolStripMenuItem streamTextColorItem, streamMetaColorItem; // 文字の色 submenu with swatches
        private ToolStripMenuItem streamOverrideFontItem;                  // 上書きフォントを使う toggle
        private ToolStripControlHost streamTransparencyHost;               // 表示設定 menu: the slider row
        private TrackBar streamTransparencyBar;
        private Label streamTransparencyLabel, streamTransparencyValue;

        internal bool IsStreamMode { get { return streamOverlay != null; } }

        // 表示設定 for the stream comments: size, fields, the slide-in and the skin (StreamTemplates.Catalog).
        private void AddStreamLookItems(ToolStripItemCollection items, ToolStripDropDown owner)
        {
            // Text size: 0 follows the comment view's size.
            var size = new ToolStripMenuItem("文字サイズ");
            var sizes = new List<ToolStripMenuItem>();
            foreach (int px in new[] { 0, 14, 16, 18, 20, 24, 28, 32, 40, 48 })
            {
                int value = px;
                var item = new ToolStripMenuItem(px == 0 ? "コメント欄と同じ" : px + " px", null, delegate { if (UserConfig == null) return; UserConfig.StreamFontSize = value; RefreshStream(); }) { Tag = px };
                sizes.Add(item);
                size.DropDownItems.Add(item);
            }
            items.Add(size);
            // Fields shown above each comment, for the stream window only; ticking keeps the list open.
            var fields = new ToolStripMenuItem("表示項目");
            var fieldItems = new List<ToolStripMenuItem>();
            foreach (var field in new[] { new[] { "number", "レス番号" }, new[] { "name", "名前" }, new[] { "date", "日付" }, new[] { "time", "時間" }, new[] { "id", "ID" } })
            {
                string key = field[0];
                var item = new ToolStripMenuItem(field[1]) { Tag = key };
                // Checked = shown; set after the toggle (ItemClicked comes before Click).
                item.Click += delegate { ToggleStreamField(key); item.Checked = StreamField(key); };
                fieldItems.Add(item);
                fields.DropDownItems.Add(item);
            }
            fields.DropDown.Closing += (s, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true; };
            items.Add(fields);
            items.Add(new ToolStripSeparator());
            // Text colors over any skin; スキン既定 clears the override ("" = each skin's own color).
            var streamColors = new ToolStripMenuItem("文字の色");
            streamTextColorItem = new ToolStripMenuItem("本文…", null, delegate { ChooseStreamColor(true); });
            streamMetaColorItem = new ToolStripMenuItem("表示項目行…", null, delegate { ChooseStreamColor(false); });
            var streamColorResetItem = new ToolStripMenuItem("スキン既定に戻す", null, delegate {
                if (UserConfig == null) return;
                UserConfig.StreamTextColorHtml = ""; UserConfig.StreamMetaColorHtml = "";
                SyncStreamColorItems(); RefreshStream();
            });
            streamColors.DropDownItems.AddRange(new ToolStripItem[] { streamTextColorItem, streamMetaColorItem, new ToolStripSeparator(), streamColorResetItem });
            items.Add(streamColors);
            items.Add(new ToolStripSeparator());
            // 上書きフォント: panel skins (和風, ターミナル, RPG...) keep their own face unless this is ticked.
            streamOverrideFontItem = new ToolStripMenuItem("上書きフォントを使う", null, delegate {
                if (UserConfig == null) return;
                UserConfig.StreamOverrideFont = !UserConfig.StreamOverrideFont;
                SyncStreamLookItems(); RefreshStream();
            });
            items.Add(streamOverrideFontItem);
            items.Add(new ToolStripSeparator());
            var intro = new ToolStripMenuItem("新着をスライドで表示", null, delegate {
                if (UserConfig == null) return;
                UserConfig.StreamIntro = !UserConfig.StreamIntro;
            });
            items.Add(intro);
            // The skins last, in their own list: size and fields are changed far more often.
            items.Add(new ToolStripSeparator());
            var skins = new ToolStripMenuItem("スキン");
            var choices = new List<ToolStripMenuItem>();
            foreach (var entry in StreamTemplates.Catalog)
            {
                string id = entry[0];
                var item = new ToolStripMenuItem(entry[1], null, delegate { SetStreamTemplate(id); }) { Tag = id };
                choices.Add(item);
                skins.DropDownItems.Add(item);
            }
            items.Add(skins);
            items.Add(new ToolStripSeparator());
            // 背景の透明度: a slider row right in this menu (same setting as the 配信 tab).
            var transparencyRow = new Panel { Width = 300, Height = 30 };
            streamTransparencyLabel = new Label { Text = "背景の透明度", Left = 6, Top = 8, AutoSize = true };
            streamTransparencyBar = new TrackBar { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Left = 112, Top = 2, Width = 150 };
            streamTransparencyValue = new Label { Left = 266, Top = 8, Width = 34, Text = "0%" };
            streamTransparencyBar.ValueChanged += delegate {
                streamTransparencyValue.Text = streamTransparencyBar.Value + "%";
                if (UserConfig != null) { UserConfig.StreamBackgroundTransparency = streamTransparencyBar.Value; RefreshStream(); }
            };
            transparencyRow.Controls.AddRange(new Control[] { streamTransparencyLabel, streamTransparencyBar, streamTransparencyValue });
            streamTransparencyHost = new ToolStripControlHost(transparencyRow) { AutoSize = false, Width = 300, Height = 30 };
            items.Add(streamTransparencyHost);
            owner.Opening += delegate {
                string current = UserConfig == null || string.IsNullOrEmpty(UserConfig.StreamTemplate) ? StreamTemplates.Outline : UserConfig.StreamTemplate;
                foreach (var item in choices) item.Checked = (string)item.Tag == current;
                intro.Checked = UserConfig != null && UserConfig.StreamIntro;
                foreach (var item in sizes) item.Checked = UserConfig != null && (int)item.Tag == UserConfig.StreamFontSize;
                foreach (var item in fieldItems) item.Checked = StreamField((string)item.Tag);
                if (streamTransparencyBar != null && UserConfig != null)
                {
                    streamTransparencyBar.Value = Math.Max(0, Math.Min(100, UserConfig.StreamBackgroundTransparency));
                    streamTransparencyValue.Text = streamTransparencyBar.Value + "%";
                    // The theme walk covers the row, but keep it readable even before one runs.
                    streamTransparencyLabel.ForeColor = windowTheme.Text;
                    streamTransparencyValue.ForeColor = windowTheme.Text;
                }
                SyncStreamLookItems();
            };
        }

        // The 文字の色 items: swatches show the current colors (half black/white while unset).
        private void SyncStreamColorItems()
        {
            if (UserConfig == null || streamTextColorItem == null) return;
            SetStreamSwatch(streamTextColorItem, UserConfig.StreamTextColorHtml, Color.White);
            SetStreamSwatch(streamMetaColorItem, UserConfig.StreamMetaColorHtml, Color.FromArgb(214, 222, 233));
        }

        // The look items that show state: the color swatches and the 上書きフォント check.
        private void SyncStreamLookItems()
        {
            SyncStreamColorItems();
            if (streamOverrideFontItem != null && UserConfig != null) streamOverrideFontItem.Checked = UserConfig.StreamOverrideFont;
        }

        private void ChooseStreamColor(bool text)
        {
            if (UserConfig == null) return;
            string html = text ? UserConfig.StreamTextColorHtml : UserConfig.StreamMetaColorHtml;
            Color fallback = text ? Color.White : Color.FromArgb(214, 222, 233);
            var current = string.IsNullOrEmpty(html) ? fallback : FormFreeTelop.ParseColor(html, fallback);
            using (var dialog = new ColorDialog { FullOpen = true, Color = current })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string picked = ColorTranslator.ToHtml(Color.FromArgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
                if (text) UserConfig.StreamTextColorHtml = picked; else UserConfig.StreamMetaColorHtml = picked;
            }
            SyncStreamColorItems();
            RefreshStream();
        }

        // Unset colors show a half black / half white swatch: "the skin's own color".
        private static void SetStreamSwatch(ToolStripMenuItem item, string html, Color fallback)
        {
            if (item == null) return;
            var swatch = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(swatch))
            {
                if (string.IsNullOrEmpty(html))
                {
                    using (var l = new SolidBrush(Color.Black)) g.FillRectangle(l, 1, 1, 7, 14);
                    using (var r = new SolidBrush(Color.White)) g.FillRectangle(r, 8, 1, 7, 14);
                }
                else using (var fill = new SolidBrush(FormFreeTelop.ParseColor(html, fallback))) g.FillRectangle(fill, 1, 1, 14, 14);
                g.DrawRectangle(Pens.Gray, 1, 1, 13, 13);
            }
            if (item.Image != null) item.Image.Dispose();
            item.Image = swatch;
        }

        private void SetStreamTemplate(string id)
        {
            if (UserConfig == null) return;
            UserConfig.StreamTemplate = id;
            RefreshStream();
        }

        private void RefreshStream() { if (streamOverlay != null) streamOverlay.RenderIfChanged(); }

        private bool StreamField(string key)
        {
            var c = UserConfig;
            if (c == null) return false;
            switch (key)
            {
                case "number": return c.StreamShowNumber;
                case "name": return c.StreamShowName;
                case "date": return c.StreamShowDate;
                case "time": return c.StreamShowTime;
                default: return c.StreamShowID;
            }
        }

        private void ToggleStreamField(string key)
        {
            var c = UserConfig;
            if (c == null) return;
            switch (key)
            {
                case "number": c.StreamShowNumber = !c.StreamShowNumber; break;
                case "name": c.StreamShowName = !c.StreamShowName; break;
                case "date": c.StreamShowDate = !c.StreamShowDate; break;
                case "time": c.StreamShowTime = !c.StreamShowTime; break;
                default: c.StreamShowID = !c.StreamShowID; break;
            }
            RefreshStream();
        }

        internal void ToggleStreamMode()
        {
            if (IsStreamMode) ExitStreamMode(); else EnterStreamMode();
        }

        private void EnterStreamMode()
        {
            if (IsStreamMode || UserConfig == null) return;
            Rectangle bounds = UserConfig.StreamOverlayBounds;
            if (bounds.Width < 80 || bounds.Height < 60 || !OnAnyScreen(bounds))
                bounds = webBrowser.RectangleToScreen(webBrowser.ClientRectangle);
            streamOverlay = new FormStreamOverlay(() => responses, bounds);
            streamOverlay.FormClosed += delegate { if (streamOverlay != null) ExitStreamMode(); };
            streamBar = new OverlayHoverBar(streamOverlay, ExitStreamMode);
            streamOverlay.Show();
            if (streamButton != null) streamButton.Checked = true;
        }

        private void ExitStreamMode()
        {
            if (!IsStreamMode) return;
            var overlay = streamOverlay;
            streamOverlay = null;
            UserConfig.StreamOverlayBounds = overlay.Bounds;
            streamBar.Dispose(); streamBar = null;
            if (!overlay.IsDisposed) { overlay.Close(); overlay.Dispose(); }
            if (streamButton != null) streamButton.Checked = false;
        }

        private static bool OnAnyScreen(Rectangle bounds)
        {
            foreach (var screen in Screen.AllScreens) if (screen.WorkingArea.IntersectsWith(bounds)) return true;
            return false;
        }
    }
}

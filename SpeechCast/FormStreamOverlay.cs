// Stream comments: the comment feed in a transparent overlay window, 2026-10-19. GPLv2.
// Text is drawn like the caption: white with a black outline, so it stays
// readable on any background.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SpeechCastMe
{
    internal sealed class FormStreamOverlay : OverlayWindow
    {
        private const int Inset = 10, Gap = 6;
        private readonly Func<IList<Response>> source;

        public FormStreamOverlay(Func<IList<Response>> source, Rectangle bounds) : base("Speech Cast SP 配信コメント", bounds)
        {
            this.source = source;
        }

        protected override string RenderKey()
        {
            var responses = source();
            var config = FormMain.UserConfig;
            if (config == null || responses == null) return null;
            var last = responses.Count > 0 ? responses[responses.Count - 1] : null;
            // A new newest comment starts its entrance; the first frame just shows what is there.
            string newest = last == null ? "" : last.Number + last.RawText;
            if (introKey != null && newest != introKey && last != null) introStart = DateTime.Now;
            introKey = newest;
            float progress = IntroProgress();
            SetRefreshInterval(progress < 1F ? 30 : 250);
            return RenderKeyFor(config, responses, progress);
        }

        // The look fields that change the picture; a new comment or any color/font/skin change re-renders.
        internal static string RenderKeyFor(UserConfig config, IList<Response> responses, float progress)
        {
            var last = responses != null && responses.Count > 0 ? responses[responses.Count - 1] : null;
            return string.Join("|", progress < 1F ? ((int)(progress * 24)).ToString() : "-", responses == null ? 0 : responses.Count, last == null ? "" : last.Number + last.RawText, responses != null && responses.Count > 0 ? responses[0].Number : 0,
                config.StreamFontName, config.StreamFontSize, config.CommentFontSize, config.CommentLayout,
                config.StreamShowNumber, config.StreamShowName, config.StreamShowDate, config.StreamShowTime, config.StreamShowID, config.StreamTemplate,
                config.StreamTextColorHtml, config.StreamMetaColorHtml, config.StreamOverrideFont, config.StreamBackgroundTransparency);
        }

        // The newest comment slides in for IntroMilliseconds after it arrives.
        private const double IntroMilliseconds = 400;
        private string introKey;
        private DateTime introStart = DateTime.MinValue;

        private float IntroProgress()
        {
            var config = FormMain.UserConfig;
            if (config == null || !config.StreamIntro) return 1F;
            return (float)Math.Min(1.0, (DateTime.Now - introStart).TotalMilliseconds / IntroMilliseconds);
        }

        protected override Bitmap Render(Size size) { return RenderFrame(source(), size, IntroProgress()); }

        internal static Bitmap RenderFrame(IList<Response> responses, Size size) { return RenderFrame(responses, size, 1F); }

        // Newest comment at the bottom, older ones stacked above until the top edge.
        internal static Bitmap RenderFrame(IList<Response> responses, Size size, float introProgress)
        {
            var config = FormMain.UserConfig;
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.Transparent);
                int inset = Inset;
                bool twoLine = config.CommentLayout == "two" || config.CommentLayout == "named";
                float pixels = Math.Max(10, Math.Min(80, config.StreamFontSize > 0 ? config.StreamFontSize : config.CommentFontSize));
                string fontName = string.IsNullOrEmpty(config.StreamFontName) ? BundledFont.FamilyName : config.StreamFontName;
                using (var intro = introProgress < 1F && responses.Count > 0 ? new IntroLayer(size, introProgress, g) : null)
                {
                if (!string.IsNullOrEmpty(config.StreamTemplate)
                    && config.StreamTemplate != StreamTemplates.Outline
                    && config.StreamTemplate != StreamTemplates.OutlineBg)
                {
                    StreamTemplates.Draw(g, config.StreamTemplate, responses, size, r => Header(r, config), fontName, pixels, inset, Gap, intro, config);
                    return bitmap;
                }
                var body = Style(fontName, pixels, FormFreeTelop.ParseColor(config.StreamTextColorHtml, Color.White));
                var meta = Style(fontName, pixels * 0.78F, FormFreeTelop.ParseColor(config.StreamMetaColorHtml, Color.FromArgb(214, 222, 233)));
                // 縁取り skin に背景パネルはないので、透明度スライダーは文字と縁取りのアルファに効く。
                // （縁取り（背景つき）は板が背景なのでここでは文字を薄めない。）
                float inkScale = config.StreamTemplate == StreamTemplates.OutlineBg
                    ? 1F
                    : Math.Max(0F, Math.Min(1F, (100F - config.StreamBackgroundTransparency) / 100F));
                if (inkScale < 0.999F) { ScaleInk(body, inkScale); ScaleInk(meta, inkScale); }
                // 縁取り（背景つき）: a dark plate behind the text; the slider fades only this plate.
                if (config.StreamTemplate == StreamTemplates.OutlineBg)
                {
                    int plateAlpha = (int)(220F * Math.Max(0F, Math.Min(1F, (100F - config.StreamBackgroundTransparency) / 100F)));
                    if (plateAlpha > 0)
                    {
                        var plate = new RectangleF(2F, 2F, size.Width - 4F, size.Height - 4F);
                        using (var platePath = ToolbarIcons.RoundRect(plate.X, plate.Y, plate.Width, plate.Height, 10F))
                        using (var plateBrush = new SolidBrush(Color.FromArgb(plateAlpha, 12, 14, 18)))
                            g.FillPath(plateBrush, platePath);
                    }
                }
                int width = size.Width - inset * 2;
                int bottom = size.Height - inset;
                using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
                using (var bodyFont = body.CreateFont())
                using (var metaFont = meta.CreateFont())
                {
                    format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                    for (int i = responses.Count - 1; i >= 0 && bottom > 0 && width > 0; i--)
                    {
                    var d = i == responses.Count - 1 && intro != null ? intro.Graphics : g;
                        string header = Header(responses[i], config);
                        string text = (responses[i].Text ?? "").Replace("\r\n", "\n");
                        if (!twoLine && header.Length > 0) { text = header + "  " + text; header = ""; }
                        int bodyHeight = Measure(g, text, bodyFont, width, format);
                        int metaHeight = header.Length > 0 ? Measure(g, header, metaFont, width, format) : 0;
                        int top = bottom - bodyHeight - metaHeight;
                        if (metaHeight > 0) CaptionRasterizer.DrawOutlined(d, new Rectangle(inset, top, width, metaHeight), header, meta, false);
                        CaptionRasterizer.DrawOutlined(d, new Rectangle(inset, top + metaHeight, width, bodyHeight), text, body, false);
                        bottom = top - Gap;
                    }
                    if (intro != null) intro.Finish(g);
                }
                }
            }
            return bitmap;
        }

        internal static CaptionFont Style(string name, float pixels, Color color)
        {
            var style = new CaptionFont { Name = string.IsNullOrEmpty(name) ? "Meiryo" : name, Size = pixels * 72F / 96F, BorderSize = 3, Bold = false };
            style.Colors.HighForeColor = color;
            style.Colors.LowForeColor = color;
            style.Colors.BorderColor = Color.Black;
            return style;
        }

        // Fade every ink of a caption style (text and its outline) for the transparency slider.
        private static void ScaleInk(CaptionFont style, float scale)
        {
            style.Colors.HighForeColor = Fade(style.Colors.HighForeColor, scale);
            style.Colors.LowForeColor = Fade(style.Colors.LowForeColor, scale);
            style.Colors.BorderColor = Fade(style.Colors.BorderColor, scale);
        }

        private static Color Fade(Color c, float scale)
        {
            return scale >= 0.999F ? c : Color.FromArgb(Math.Max(0, Math.Min(255, (int)(c.A * scale))), c.R, c.G, c.B);
        }

        internal static int Measure(Graphics g, string text, Font font, int width, StringFormat format)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return (int)Math.Ceiling(g.MeasureString(text, font, width, format).Height) + 2;
        }

        private static string Header(Response response, UserConfig config)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(response.SourceLabel)) parts.Add(response.SourceLabel);
            if (config.StreamShowNumber) parts.Add(response.DisplayNumber + ":");
            if (config.StreamShowName && !string.IsNullOrEmpty(response.Name)) parts.Add(response.Name);
            string timestamp = response.DateTime ?? "";
            if (config.StreamShowDate) { var m = Regex.Match(timestamp, @"\d{4}/\d{1,2}/\d{1,2}(?:[（(][^）)]*[）)])?"); if (m.Success) parts.Add(m.Value); }
            if (config.StreamShowTime) { var m = Regex.Match(timestamp, @"\d{1,2}:\d{2}"); if (m.Success) parts.Add(m.Value); }
            if (config.StreamShowID && !string.IsNullOrEmpty(response.ID)) parts.Add("ID:" + response.ID);
            return string.Join(" ", parts);
        }
    }
}

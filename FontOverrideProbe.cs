// Offscreen verification for the stream-window font override (StreamOverrideFont). GPLv2.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;

class FontOverrideProbe
{
    static int failures = 0;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) failures++; }
    static Type T(Assembly a, string name) { return a.GetType("SpeechCastMe." + name); }

    // Compare the VISIBLE picture: pixels with alpha below 8 are invisible either way.
    static int Diff(Bitmap a, Bitmap b)
    {
        int d = 0;
        for (int y = 0; y < Math.Min(a.Height, b.Height); y += 2)
            for (int x = 0; x < Math.Min(a.Width, b.Width); x += 2)
            {
                Color p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                bool pv = p.A >= 8, qv = q.A >= 8;
                if (pv != qv) { d++; continue; }
                if (pv && (Math.Abs(p.R - q.R) > 24 || Math.Abs(p.G - q.G) > 24 || Math.Abs(p.B - q.B) > 24)) d++;
            }
        return d;
    }

    class HeaderHolder<T> { public Func<T, string> Get() { return r => "1:"; } }

    static void Set(object o, string field, object value)
    {
        FieldInfo f = o.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) throw new Exception("no field " + field);
        f.SetValue(o, value);
    }

    static object Get(object o, string field)
    {
        FieldInfo f = o.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return f == null ? null : f.GetValue(o);
    }

    [STAThread]
    static void Main()
    {
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        var asm = Assembly.GetExecutingAssembly();
        var templates = T(asm, "StreamTemplates");
        var overlay = T(asm, "FormStreamOverlay");
        var configType = T(asm, "UserConfig");
        var responseType = T(asm, "Response");

        T(asm, "BundledFont").GetProperty("Family", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null, null);

        IList responses = (IList)typeof(List<>).MakeGenericType(responseType).GetConstructor(Type.EmptyTypes).Invoke(null);
        for (int i = 1; i <= 3; i++)
        {
            object r = Activator.CreateInstance(responseType, true);
            Set(r, "Number", i);
            Set(r, "SourceNumber", i);
            Set(r, "Text", "テストコメント" + i + " ABC 123");
            Set(r, "RawText", "テストコメント" + i);
            Set(r, "Name", "名無し" + i);
            Set(r, "ID", "id" + i);
            Set(r, "DateTime", "2026-11-03 21:00");
            responses.Add(r);
        }

        MethodInfo draw = null;
        foreach (MethodInfo m in templates.GetMethods(BindingFlags.NonPublic | BindingFlags.Static))
            if (m.Name == "Draw" && m.GetParameters().Length == 11) draw = m;
        Check(draw != null, "StreamTemplates.Draw(config) overload exists");

        var listType = typeof(HeaderHolder<>).MakeGenericType(responseType);
        object header = listType.GetMethod("Get").Invoke(Activator.CreateInstance(listType), null);

        Func<string, string, bool, Bitmap> render = (skin, font, overrideOn) =>
        {
            object config = Activator.CreateInstance(configType);
            Set(config, "StreamTemplate", skin);
            Set(config, "StreamFontName", font);
            Set(config, "StreamFontSize", 24);
            Set(config, "StreamOverrideFont", overrideOn);
            var bmp = new Bitmap(420, 260, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
                draw.Invoke(null, new object[] { g, skin, responses, new Size(420, 260), header, font, 24F, 8, 6, null, config });
            return bmp;
        };

        // Fonts that actually resolve on this machine: MakeFont falls back to the default
        // face for missing ones, so comparisons need two DIFFERENT installed faces.
        Func<string, bool> hasFont = name =>
        {
            try { using (var f = new Font(name, 12F)) return f.Name == name; } catch { return false; }
        };
        string pickerFont = null, otherFont = null;
        foreach (string cand in new[] { "Segoe UI", "Meiryo", "MS Gothic", "Yu Gothic UI", "Segoe UI", "Arial" })
            if (hasFont(cand) && cand != pickerFont) { if (pickerFont == null) pickerFont = cand; else if (otherFont == null) otherFont = cand; }
        Console.WriteLine("picker font: " + pickerFont + " / other font: " + otherFont);

        using (Bitmap washiOff = render("washi", pickerFont, false))
        using (Bitmap washiOn = render("washi", pickerFont, true))
            Check(Diff(washiOff, washiOn) > 50, "和風: ONでピッカーのフォントに切り替わる（OFFは既定の明朝）");

        using (Bitmap termOff = render("terminal", pickerFont, false))
        using (Bitmap termOn = render("terminal", pickerFont, true))
            Check(Diff(termOff, termOn) > 50, "ターミナル: ONでフォントが変わる");
        using (Bitmap rpgOff = render("rpg", pickerFont, false))
        using (Bitmap rpgOn = render("rpg", pickerFont, true))
            Check(Diff(rpgOff, rpgOn) > 50, "RPG: ONでフォントが変わる");

        // A skin WITHOUT its own face already follows the picker with OFF.
        using (Bitmap bubbleA = render("bubble", pickerFont, false))
        using (Bitmap bubbleB = render("bubble", otherFont, false))
            Check(Diff(bubbleA, bubbleB) > 50, "吹き出し: OFFでもピッカーのフォントが効く");

        MethodInfo keyFor = overlay.GetMethod("RenderKeyFor", BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public);
        object cfg = Activator.CreateInstance(configType);
        string k1 = (string)keyFor.Invoke(null, new object[] { cfg, responses, 1F });
        Set(cfg, "StreamOverrideFont", true);
        string k2 = (string)keyFor.Invoke(null, new object[] { cfg, responses, 1F });
        Check(k1 != k2, "RenderKeyFor includes the flag (the overlay re-renders on toggle)");

        string path = Path.Combine(Path.GetTempPath(), "speechcast-probe-config.xml");
        try { File.Delete(path); } catch { }
        object save = Activator.CreateInstance(configType, new object[] { path });
        Set(save, "StreamOverrideFont", true);
        Set(save, "StreamTextColorHtml", "#123456");
        MethodInfo store = configType.GetMethod("Serialize", Type.EmptyTypes);
        MethodInfo load = configType.GetMethod("Deserialize", BindingFlags.Public | BindingFlags.Static);
        if (store != null && load != null)
        {
            store.Invoke(save, null);
            object back = load.Invoke(null, new object[] { path });
            Check((bool)Get(back, "StreamOverrideFont") && (string)Get(back, "StreamTextColorHtml") == "#123456",
                "the flag survives the config save/load round-trip");
        }
        else Console.WriteLine("SKIP config round-trip (Serialize/Deserialize not found)");

        using (Bitmap bubble = render("bubble", "Segoe UI", false))
        {
            int visible = 0;
            for (int y = 0; y < bubble.Height; y++) for (int x = 0; x < bubble.Width; x++)
                if (bubble.GetPixel(x, y).A > 10) visible++;
            Check(visible > 500, "panels still draw content on a transparent canvas");
        }

        Console.WriteLine(failures == 0 ? "ALL OK" : failures + " FAILURES");
        Environment.Exit(failures == 0 ? 0 : 1);
    }
}

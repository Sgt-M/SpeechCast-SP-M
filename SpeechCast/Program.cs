using System;
using System.Collections.Generic;
using System.Net;
using System.Windows.Forms;

namespace SpeechCastMe
{
    static class Program
    {
        /// <summary>
        /// アプリケーションのメイン エントリ ポイントです。
        /// </summary>
        [STAThread]
        static void Main()
        {
            EnableModernTls();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            AppIcon.UseAsDefault();
            Application.Run(new FormMain());
        }

        // 掲示板の多くが TLS 1.0 を拒否するようになった (2026-)。既定が Ssl3/Tls のままの
        // プロセスでは「SSL/TLS セキュリティ チャンネル」エラーでスレッドが表示できないため、
        // 起動時に TLS 1.2 (そしてお使いの OS が対応していれば 1.3) を有効化する。
        private static void EnableModernTls()
        {
            try
            {
                SecurityProtocolType proto = SecurityProtocolType.Tls12;
                // SecurityProtocolType.Tls13 は .NET Framework 4.8 + Win11 でのみ存在。
                Type enumType = typeof(SecurityProtocolType);
                foreach (string name in Enum.GetNames(enumType))
                {
                    if (name == "Tls13")
                    {
                        proto |= (SecurityProtocolType)Enum.Parse(enumType, name);
                        break;
                    }
                }
                ServicePointManager.SecurityProtocol = proto;
            }
            catch (Exception) { }
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Reflection;

namespace SpeechCastMe
{
    public partial class FormAbout : Form
    {
        public FormAbout()
        {
            InitializeComponent();

            Assembly asm = Assembly.GetEntryAssembly();

            // 表示はリリース番号＝FileVersion（AssemblyVersion は互換用で 2.0.2.6 のまま）。
            string ver = System.Diagnostics.FileVersionInfo.GetVersionInfo(asm.Location).FileVersion;
            if (string.IsNullOrEmpty(ver)) ver = asm.GetName().Version.ToString();
            labelVersion.Text += ver;
        }

        private void buttonOK_Click(object sender, EventArgs e)
        {
            Close();
        }

        private void labelVersion_Click(object sender, EventArgs e)
        {

        }
    }
}

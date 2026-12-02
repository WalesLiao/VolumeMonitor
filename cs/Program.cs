using System;
using System.Drawing;
using System.Windows.Forms;

namespace SoundWave
{
    static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            // DPI 感知交给 manifest 声明（system aware）。
            // 这里不再重复调用 SetProcessDpiAwareness：双重声明会让
            // 窗口客户区尺寸与鼠标坐标的换算基准不一致，导致按钮点不中。
            bool stats = false;
            foreach (string a in args)
            {
                string s = a.ToLowerInvariant();
                if (s == "--stats") stats = true;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                Application.ThreadException += delegate (object sender, System.Threading.ThreadExceptionEventArgs e)
                {
                    MessageBox.Show("程序出错：" + e.Exception.Message, "书声琅琅");
                };
                MainForm.ShowStats = stats;
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show("启动失败：" + ex.Message, "书声琅琅");
            }
        }
    }
}

using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using LibreHardwareMonitor.Hardware;

namespace DianLiangTongJi
{
    internal class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) { computer.Traverse(this); }
        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (IHardware sub in hardware.SubHardware) sub.Accept(this);
        }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }

    internal class MainForm : Form
    {
        private readonly string dataPath;
        private readonly Computer computer;
        private readonly PerformanceCounter cpuCounter;
        private readonly System.Windows.Forms.Timer timer;
        private readonly NotifyIcon tray;
        private readonly EventWaitHandle showEvent;
        private bool realExit;
        private DateTime lastTick;
        private int saveCount;

        private double todayKwh;
        private double totalKwh;
        private string todayDate;
        private int tierIndex;
        private double monitorWatts = 30;
        private static readonly double[] Prices = new double[] { 0.52, 0.57, 0.82 };
        private static readonly string[] TierNames = new string[] { "第一档（年用电0-2400度）", "第二档（年用电2401-4800度）", "第三档（年用电4800度以上）" };

        private Label totalPowerLabel, cpuLabel, gpuLabel, otherLabel;
        private Label todayLabel, todayCostLabel, totalLabel, totalCostLabel;
        private Label uptimeLabel, sourceLabel, autoStartLabel, priceLabel;
        private ComboBox tierBox;
        private NumericUpDown monitorBox;

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        public MainForm(EventWaitHandle showEvent)
        {
            this.showEvent = showEvent;
            dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "用电记录.txt");
            LoadData();

            Text = "电脑电量统计";
            Width = 760;
            Height = 680;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 12F);
            BackColor = Color.FromArgb(245, 247, 250);
            MinimumSize = new Size(720, 640);

            Label title = MakeLabel("电脑电量统计", 28, true, 30, 18, 500, 48);
            Controls.Add(title);
            Label sub = MakeLabel("重庆居民电价 · 自动叠加用电量 · 关闭窗口会缩小到右下角继续统计", 11, false, 32, 68, 680, 28);
            sub.ForeColor = Color.DimGray;
            Controls.Add(sub);

            totalPowerLabel = MakeLabel("当前整机功率：-- 瓦", 30, true, 30, 108, 690, 56);
            totalPowerLabel.ForeColor = Color.FromArgb(0, 102, 204);
            Controls.Add(totalPowerLabel);

            cpuLabel = MakeLabel("CPU 功率：-- 瓦", 16, false, 32, 178, 330, 36);
            gpuLabel = MakeLabel("显卡功率：-- 瓦", 16, false, 390, 178, 330, 36);
            otherLabel = MakeLabel("其他配件+显示器估算：-- 瓦", 14, false, 32, 220, 690, 34);
            Controls.Add(cpuLabel); Controls.Add(gpuLabel); Controls.Add(otherLabel);

            todayLabel = MakeLabel("今日用电：0.000 度", 20, true, 32, 272, 340, 42);
            todayCostLabel = MakeLabel("今日电费：0.00 元", 20, true, 390, 272, 340, 42);
            totalLabel = MakeLabel("累计用电：0.000 度", 20, true, 32, 326, 340, 42);
            totalCostLabel = MakeLabel("累计电费：0.00 元", 20, true, 390, 326, 340, 42);
            Controls.Add(todayLabel); Controls.Add(todayCostLabel);
            Controls.Add(totalLabel); Controls.Add(totalCostLabel);

            uptimeLabel = MakeLabel("本次开机时长：--", 15, false, 32, 386, 690, 34);
            sourceLabel = MakeLabel("功率来源：正在读取传感器…", 12, false, 32, 424, 690, 30);
            sourceLabel.ForeColor = Color.DimGray;
            autoStartLabel = MakeLabel("开机自动启动：正在设置…", 12, false, 32, 456, 690, 30);
            autoStartLabel.ForeColor = Color.DimGray;
            Controls.Add(uptimeLabel); Controls.Add(sourceLabel); Controls.Add(autoStartLabel);

            Label tierText = MakeLabel("电价档位：", 13, false, 32, 502, 100, 34);
            Controls.Add(tierText);
            tierBox = new ComboBox();
            tierBox.Location = new Point(132, 500);
            tierBox.Width = 330;
            tierBox.DropDownStyle = ComboBoxStyle.DropDownList;
            tierBox.Font = new Font("Microsoft YaHei UI", 12F);
            foreach (string n in TierNames) tierBox.Items.Add(n);
            tierBox.SelectedIndex = Math.Max(0, Math.Min(2, tierIndex));
            tierBox.SelectedIndexChanged += delegate { tierIndex = tierBox.SelectedIndex; UpdatePriceLabel(); SaveData(); RefreshCostLabels(); };
            Controls.Add(tierBox);

            priceLabel = MakeLabel("", 13, true, 480, 502, 240, 34);
            Controls.Add(priceLabel);
            UpdatePriceLabel();

            Label monitorText = MakeLabel("显示器功率（瓦）：", 13, false, 32, 550, 170, 34);
            Controls.Add(monitorText);
            monitorBox = new NumericUpDown();
            monitorBox.Location = new Point(202, 548);
            monitorBox.Width = 90;
            monitorBox.Minimum = 0;
            monitorBox.Maximum = 300;
            monitorBox.Value = (decimal)Math.Max(0, Math.Min(300, monitorWatts));
            monitorBox.Font = new Font("Microsoft YaHei UI", 12F);
            monitorBox.ValueChanged += delegate { monitorWatts = (double)monitorBox.Value; SaveData(); };
            Controls.Add(monitorBox);
            Label note = MakeLabel("整机功率含主板、内存、硬盘、风扇等估算；电量从软件打开起叠加，重启不清零。", 11, false, 310, 550, 420, 44);
            note.ForeColor = Color.DimGray;
            Controls.Add(note);

            tray = new NotifyIcon();
            tray.Icon = SystemIcons.Application;
            tray.Text = "电脑电量统计";
            tray.Visible = true;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("打开窗口", null, delegate { ShowWindow(); });
            menu.Items.Add("退出统计", null, delegate { realExit = true; SaveData(); tray.Visible = false; Close(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowWindow(); };

            computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
            try { computer.Open(); } catch { }

            try
            {
                cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                cpuCounter.NextValue();
            }
            catch { cpuCounter = null; }

            lastTick = DateTime.Now;
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += OnTick;
            timer.Start();

            Shown += delegate { SetupAutoStart(); OnTick(null, EventArgs.Empty); };
            FormClosing += OnClosing;
        }

        private Label MakeLabel(string text, float size, bool bold, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
            l.Location = new Point(x, y);
            l.Size = new Size(w, h);
            l.AutoSize = false;
            return l;
        }

        private void ShowWindow()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            SaveData();
            if (!realExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                tray.ShowBalloonTip(2000, "电脑电量统计", "已缩小到右下角，继续统计用电量。双击图标打开。", ToolTipIcon.Info);
            }
            else
            {
                tray.Visible = false;
                try { computer.Close(); } catch { }
            }
        }

        private void UpdatePriceLabel()
        {
            priceLabel.Text = "当前单价：" + Prices[tierIndex].ToString("0.00") + " 元/度";
        }

        private void RefreshCostLabels()
        {
            double price = Prices[tierIndex];
            todayLabel.Text = "今日用电：" + todayKwh.ToString("0.000") + " 度";
            todayCostLabel.Text = "今日电费：" + (todayKwh * price).ToString("0.00") + " 元";
            totalLabel.Text = "累计用电：" + totalKwh.ToString("0.000") + " 度";
            totalCostLabel.Text = "累计电费：" + (totalKwh * price).ToString("0.00") + " 元";
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (showEvent != null && showEvent.WaitOne(0)) ShowWindow();

            DateTime now = DateTime.Now;
            double dtHours = (now - lastTick).TotalHours;
            lastTick = now;
            if (dtHours < 0 || dtHours > 0.1) dtHours = 1.0 / 3600.0;

            string d = now.ToString("yyyy-MM-dd");
            if (todayDate != d) { todayDate = d; todayKwh = 0; }

            double cpuW, gpuW;
            bool cpuReal, gpuReal;
            ReadPowers(out cpuW, out gpuW, out cpuReal, out gpuReal);
            double otherW = 45 + monitorWatts;
            double totalW = cpuW + gpuW + otherW;

            double addKwh = totalW / 1000.0 * dtHours;
            todayKwh += addKwh;
            totalKwh += addKwh;

            totalPowerLabel.Text = "当前整机功率：" + totalW.ToString("0") + " 瓦";
            cpuLabel.Text = "CPU 功率：" + cpuW.ToString("0") + " 瓦" + (cpuReal ? "" : "（估算）");
            gpuLabel.Text = "显卡功率：" + gpuW.ToString("0") + " 瓦" + (gpuReal ? "" : "（估算）");
            otherLabel.Text = "其他配件+显示器估算：" + otherW.ToString("0") + " 瓦（其他配件45瓦 + 显示器" + monitorWatts.ToString("0") + "瓦）";
            sourceLabel.Text = "功率来源：" + (cpuReal || gpuReal ? "CPU/显卡传感器实测 + 其他估算" : "传感器读不到，当前为估算") + " · 每秒更新";
            tray.Text = "电脑电量统计 " + totalW.ToString("0") + "瓦 今日" + todayKwh.ToString("0.000") + "度";

            ulong ms = GetTickCount64();
            TimeSpan up = TimeSpan.FromMilliseconds(ms);
            uptimeLabel.Text = "本次开机时长：" + (int)up.TotalHours + " 小时 " + up.Minutes + " 分钟";

            RefreshCostLabels();
            saveCount++;
            if (saveCount >= 2) { saveCount = 0; SaveData(); }
        }

        private void ReadPowers(out double cpuW, out double gpuW, out bool cpuReal, out bool gpuReal)
        {
            cpuW = 0; gpuW = 0; cpuReal = false; gpuReal = false;
            try
            {
                computer.Accept(new UpdateVisitor());
                foreach (IHardware hw in computer.Hardware)
                {
                    bool isCpu = hw.HardwareType == HardwareType.Cpu;
                    bool isGpu = hw.HardwareType == HardwareType.GpuNvidia || hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuIntel;
                    if (!isCpu && !isGpu) continue;
                    double best = 0;
                    foreach (ISensor s in hw.Sensors)
                    {
                        if (s.SensorType != SensorType.Power || !s.Value.HasValue) continue;
                        double v = s.Value.Value;
                        if (v <= 0 || v > 1000) continue;
                        string name = s.Name ?? "";
                        if (isCpu && name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0) best = Math.Max(best, v);
                        else if (isGpu && name.IndexOf("Power", StringComparison.OrdinalIgnoreCase) >= 0) best = Math.Max(best, v);
                        else best = Math.Max(best, v * 0.999);
                    }
                    if (isCpu && best > 0) { cpuW = best; cpuReal = true; }
                    if (isGpu && best > 0) { gpuW = Math.Max(gpuW, best); gpuReal = true; }
                }
            }
            catch { }

            if (!cpuReal)
            {
                double usage = 20;
                try { if (cpuCounter != null) usage = Math.Max(0, Math.Min(100, cpuCounter.NextValue())); } catch { }
                cpuW = 15 + usage * 0.85;
            }
            if (!gpuReal) gpuW = 35;
        }

        private void SetupAutoStart()
        {
            try
            {
                string exe = Application.ExecutablePath;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "schtasks.exe";
                psi.Arguments = "/Create /TN \"电脑电量统计\" /TR \"\\\"" + exe + "\\\"\" /SC ONLOGON /RL HIGHEST /F";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit(15000);
                    if (p.ExitCode == 0)
                        autoStartLabel.Text = "开机自动启动：已设置（登录后自动打开，不弹管理员确认）";
                    else
                        autoStartLabel.Text = "开机自动启动：设置失败，请右键桌面快捷方式以管理员身份运行一次";
                }
            }
            catch
            {
                autoStartLabel.Text = "开机自动启动：设置失败，请右键桌面快捷方式以管理员身份运行一次";
            }
        }

        private void LoadData()
        {
            todayDate = DateTime.Now.ToString("yyyy-MM-dd");
            try
            {
                if (!File.Exists(dataPath)) return;
                foreach (string line in File.ReadAllLines(dataPath))
                {
                    string[] parts = line.Split(new char[] { '=' }, 2);
                    if (parts.Length != 2) continue;
                    string k = parts[0].Trim(), v = parts[1].Trim();
                    double num;
                    if (k == "今日日期") todayDate = v;
                    else if (k == "今日用电度" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out num)) todayKwh = num;
                    else if (k == "累计用电度" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out num)) totalKwh = num;
                    else if (k == "电价档位" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out num)) tierIndex = (int)num;
                    else if (k == "显示器瓦数" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out num)) monitorWatts = num;
                }
                if (todayDate != DateTime.Now.ToString("yyyy-MM-dd"))
                {
                    todayDate = DateTime.Now.ToString("yyyy-MM-dd");
                    todayKwh = 0;
                }
            }
            catch { }
        }

        private void SaveData()
        {
            try
            {
                string[] lines = new string[]
                {
                    "今日日期=" + todayDate,
                    "今日用电度=" + todayKwh.ToString("0.000000", CultureInfo.InvariantCulture),
                    "累计用电度=" + totalKwh.ToString("0.000000", CultureInfo.InvariantCulture),
                    "电价档位=" + tierIndex.ToString(CultureInfo.InvariantCulture),
                    "显示器瓦数=" + monitorWatts.ToString("0", CultureInfo.InvariantCulture),
                    "说明=重庆居民电价 第一档0.52元/度 第二档0.57元/度 第三档0.82元/度"
                };
                File.WriteAllLines(dataPath, lines);
            }
            catch { }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool created;
            using (Mutex mutex = new Mutex(true, "电脑电量统计_单例", out created))
            using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "电脑电量统计_打开窗口"))
            {
                if (!created)
                {
                    showEvent.Set();
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(showEvent));
            }
        }
    }
}

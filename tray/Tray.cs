// Tray.cs is monitor-switch's Windows tray app: the same PC / Laptop switch as the Car Thing,
// for when the Car Thing isn't there. build.ps1 compiles it together with
// ../extension/DisplayHost.cs, so both use the same DisplayCtl code.
//
// What it does:
//   - shows a tray icon with the monitor's state, and a menu: PC (monitor on in Windows),
//     Laptop (monitor off in Windows), Restore all screens (Windows' "Extend" layout)
//   - remembers the last mode it saw, in %APPDATA%\monitor-switch\tray.ini
//   - at login, if the last mode was Laptop and Windows turned the monitor back on, turns it
//     off again
//
// It opens no network connections and changes nothing in the registry. The only file it
// writes is tray.ini. It starts no processes, except Notepad when you choose "Edit settings".
//
// Run from a script, it does one thing and exits:
//   MonitorSwitchTray.exe status | pc | laptop | restore
//
// C# 5 only, to match DisplayHost.cs: no string interpolation, ?. or out var.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MonitorSwitch
{
    static class TrayProgram
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int processId);

        [STAThread]
        static int Main(string[] args)
        {
            SetProcessDPIAware();
            if (args.Length > 0) return Cli(args[0].ToLowerInvariant());

            bool first;
            using (var mutex = new Mutex(true, @"Local\MonitorSwitchTray", out first))
            {
                if (!first) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayContext());
            }
            return 0;
        }

        // a winexe has no console of its own, so print to the one it was started from
        static int Cli(string command)
        {
            AttachConsole(-1);
            var settings = Settings.Load();
            try
            {
                string text;
                if (command == "status") text = Describe(DisplayCtl.Status());
                else if (command == "pc") text = DisplayCtl.Enable();
                else if (command == "laptop") text = DisplayCtl.Disable(settings.Monitor);
                else if (command == "restore") text = DisplayCtl.Extend();
                else
                {
                    Console.WriteLine("usage: MonitorSwitchTray.exe [status | pc | laptop | restore]");
                    return 2;
                }
                Console.WriteLine(text);
                return text.StartsWith("FAILED") || text.StartsWith("refused") ? 1 : 0;
            }
            catch (Exception e)
            {
                Console.WriteLine("error: " + e.Message);
                return 1;
            }
        }

        public static string Describe(List<DisplayCtl.Target> targets)
        {
            return string.Join("\n", targets.Select(t =>
                t.Name + " [" + t.Tech + "] connected=" + t.Available + " on=" + t.Active +
                (t.Active ? " at " + t.X + "," + t.Y + (t.Primary ? " MAIN" : "") : "")).ToArray());
        }
    }

    // %APPDATA%\monitor-switch\tray.ini, one key=value per line
    class Settings
    {
        public string Monitor = "AW2721D";
        public string Mode = "";                // "pc", "laptop", or "" before the first one is seen
        public bool RestoreAtLogin = true;

        static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "monitor-switch"); } }
        public static string FilePath { get { return Path.Combine(Dir, "tray.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0 || raw.TrimStart().StartsWith("#")) continue;
                    string key = raw.Substring(0, eq).Trim().ToLowerInvariant(), value = raw.Substring(eq + 1).Trim();
                    if (key == "monitor" && value.Length > 0) s.Monitor = value;
                    else if (key == "mode") s.Mode = value.ToLowerInvariant();
                    else if (key == "restoreatlogin") s.RestoreAtLogin = value.ToLowerInvariant() != "false";
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath,
                "# monitor-switch tray settings\r\n" +
                "# monitor: part of the monitor's name in Settings > Display > Advanced display\r\n" +
                "monitor=" + Monitor + "\r\n" +
                "# mode: the last mode seen, pc or laptop. Written by the tray app.\r\n" +
                "mode=" + Mode + "\r\n" +
                "# restoreAtLogin: at login, turn the monitor off again if mode is laptop\r\n" +
                "restoreAtLogin=" + (RestoreAtLogin ? "true" : "false") + "\r\n",
                new UTF8Encoding(false));
        }
    }

    class TrayContext : ApplicationContext
    {
        const int POLL_MS = 2000;
        // how long after login to keep trying to put Laptop mode back, while Windows brings
        // the monitors up
        const int LOGIN_WINDOW_MS = 90000;

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

        readonly NotifyIcon icon = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem stateItem = new ToolStripMenuItem { Enabled = false };
        readonly ToolStripMenuItem pcItem = new ToolStripMenuItem("PC (monitor on in Windows)");
        readonly ToolStripMenuItem laptopItem = new ToolStripMenuItem("Laptop (monitor off in Windows)");
        readonly ToolStripMenuItem restoreItem = new ToolStripMenuItem("Restore all screens");
        readonly ToolStripMenuItem loginItem = new ToolStripMenuItem("Put Laptop mode back at login") { CheckOnClick = true };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = POLL_MS };
        readonly Stopwatch sinceStart = Stopwatch.StartNew();

        Settings settings = Settings.Load();
        bool loginPending;
        DateTime settingsWritten = DateTime.MinValue;
        string lastIconKey = "";
        IntPtr iconHandle = IntPtr.Zero;

        public TrayContext()
        {
            pcItem.Click += delegate { Act("pc"); };
            laptopItem.Click += delegate { Act("laptop"); };
            restoreItem.Click += delegate { Act("restore"); };
            loginItem.Checked = settings.RestoreAtLogin;
            loginItem.CheckedChanged += delegate { settings.RestoreAtLogin = loginItem.Checked; SaveQuietly(); };
            var editItem = new ToolStripMenuItem("Edit settings");
            editItem.Click += delegate { EditSettings(); };
            var exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += delegate { ExitThread(); };

            menu.Items.AddRange(new ToolStripItem[] {
                stateItem, new ToolStripSeparator(), pcItem, laptopItem, new ToolStripSeparator(),
                restoreItem, new ToolStripSeparator(), loginItem, editItem, exitItem });
            menu.Opening += delegate { Poll(); };

            icon.ContextMenuStrip = menu;
            // a left click opens the same menu, so nothing switches by accident
            icon.MouseUp += (s, e) => {
                if (e.Button != MouseButtons.Left) return;
                var show = typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (show != null) show.Invoke(icon, null);
            };
            icon.Text = "monitor-switch";
            SetIcon(null);
            icon.Visible = true;

            loginPending = settings.RestoreAtLogin && settings.Mode == "laptop";
            timer.Tick += delegate { Poll(); };
            timer.Start();
            Poll();
        }

        DisplayCtl.Target Find(List<DisplayCtl.Target> targets)
        {
            return targets.FirstOrDefault(t => t.Name.IndexOf(settings.Monitor, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        void Poll()
        {
            ReloadIfEdited();
            List<DisplayCtl.Target> targets;
            try { targets = DisplayCtl.Status(); }
            catch (Exception e) { Show(null, "Can't read the monitors: " + e.Message); return; }
            var target = Find(targets);

            if (loginPending)
            {
                if (target != null && target.Active)
                {
                    loginPending = false;
                    string text = DisplayCtl.Disable(settings.Monitor);
                    Notify("Laptop mode put back", Sentence(text) + " Choose PC in the tray menu to turn it back on.", !text.StartsWith("turned off"));
                    try { targets = DisplayCtl.Status(); target = Find(targets); } catch (Exception) { }
                }
                else if ((target != null && target.Available) || sinceStart.ElapsedMilliseconds > LOGIN_WINDOW_MS)
                {
                    // already off, or it never showed up: nothing to put back
                    loginPending = false;
                }
            }

            // follow the real state, whoever changed it (this menu, the Car Thing, Windows
            // Settings), but not while the login check is still waiting to act on the old one
            if (!loginPending && target != null)
            {
                string mode = target.Active ? "pc" : target.Available ? "laptop" : "";
                if (mode != "" && mode != settings.Mode)
                {
                    settings.Mode = mode;
                    SaveQuietly();
                }
            }
            Show(target, null);
        }

        void Show(DisplayCtl.Target target, string error)
        {
            string name = settings.Monitor;
            string state;
            if (error != null) state = error;
            else if (target == null) state = name + ": not connected";
            else if (target.Active) state = target.Name + ": on" + (target.Primary ? " (main display)" : "");
            else state = target.Name + ": off in Windows";
            stateItem.Text = state;

            bool on = target != null && target.Active;
            pcItem.Checked = on;
            laptopItem.Checked = target != null && !target.Active;
            pcItem.Enabled = !on;
            laptopItem.Enabled = on;

            string tip = "monitor-switch: " + (error != null ? "error" : target == null ? name + " not connected" : on ? name + " on (PC)" : name + " off (Laptop)");
            icon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            SetIcon(error != null ? (bool?)null : on);
        }

        void Act(string action)
        {
            loginPending = false;
            string text;
            try
            {
                if (action == "pc") text = DisplayCtl.Enable();
                else if (action == "laptop") text = DisplayCtl.Disable(settings.Monitor);
                else text = DisplayCtl.Extend();
            }
            catch (Exception e) { text = "FAILED: " + e.Message; }

            Poll();
            var target = SafeFind();
            bool ok = action == "pc" ? target != null && target.Active
                : action == "laptop" ? target == null || !target.Active
                : !text.StartsWith("FAILED");
            if (action == "pc" && !ok)
                text += target != null && target.Available ? ". It is still off in Windows" : ". Windows can't see it: switch the monitor's input to DisplayPort, then try again";
            if (!ok) Notify("monitor-switch", Sentence(text), true);
        }

        DisplayCtl.Target SafeFind()
        {
            try { return Find(DisplayCtl.Status()); } catch (Exception) { return null; }
        }

        void EditSettings()
        {
            try
            {
                if (!File.Exists(Settings.FilePath)) SaveQuietly();
                Process.Start("notepad.exe", "\"" + Settings.FilePath + "\"");
            }
            catch (Exception e) { Notify("monitor-switch", "Can't open the settings: " + e.Message, true); }
        }

        // picks up edits made in Notepad; the mode stays what the tray app last saw
        void ReloadIfEdited()
        {
            DateTime written;
            try { written = File.Exists(Settings.FilePath) ? File.GetLastWriteTimeUtc(Settings.FilePath) : DateTime.MinValue; }
            catch (Exception) { return; }
            if (written == settingsWritten) return;
            settingsWritten = written;
            var loaded = Settings.Load();
            settings.Monitor = loaded.Monitor;
            settings.RestoreAtLogin = loaded.RestoreAtLogin;
            loginItem.Checked = settings.RestoreAtLogin;
        }

        void SaveQuietly()
        {
            try { settings.Save(); settingsWritten = File.GetLastWriteTimeUtc(Settings.FilePath); }
            catch (Exception e) { Notify("monitor-switch", "Can't save the settings: " + e.Message, true); }
        }

        void Notify(string title, string text, bool warning)
        {
            icon.ShowBalloonTip(5000, title, text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        static string Sentence(string text)
        {
            text = text.Trim();
            if (text.Length == 0) return text;
            text = char.ToUpperInvariant(text[0]) + text.Substring(1);
            return ".!?)".IndexOf(text[text.Length - 1]) >= 0 ? text : text + ".";
        }

        // a small monitor: blue and lit when it's on (PC), grey and empty when it's off (Laptop),
        // amber when the state can't be read
        void SetIcon(bool? on)
        {
            string key = on.HasValue ? (on.Value ? "on" : "off") : "unknown";
            if (key == lastIconKey) return;
            lastIconKey = key;

            int size = SystemInformation.SmallIconSize.Width;
            Color stroke = on == true ? Color.FromArgb(0, 168, 232) : on == false ? Color.FromArgb(150, 156, 164) : Color.FromArgb(255, 176, 102);
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float u = size / 16f;
                using (var pen = new Pen(stroke, 1.6f * u))
                using (var fill = new SolidBrush(Color.FromArgb(on == true ? 110 : 0, stroke)))
                using (var stand = new SolidBrush(stroke))
                {
                    var screen = new RectangleF(1.5f * u, 2f * u, 13f * u, 9f * u);
                    g.FillRectangle(fill, screen);
                    g.DrawRectangle(pen, screen.X, screen.Y, screen.Width, screen.Height);
                    g.FillRectangle(stand, 7f * u, 11.5f * u, 2f * u, 2f * u);
                    g.FillRectangle(stand, 4.5f * u, 13.5f * u, 7f * u, 1.5f * u);
                    if (on == false) g.DrawLine(pen, 4f * u, 9f * u, 12f * u, 4f * u);
                }
                IntPtr handle = bmp.GetHicon();
                var old = icon.Icon;
                icon.Icon = Icon.FromHandle(handle);
                if (old != null) old.Dispose();
                if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
                iconHandle = handle;
            }
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            icon.Visible = false;
            icon.Dispose();
            if (iconHandle != IntPtr.Zero) DestroyIcon(iconHandle);
            base.ExitThreadCore();
        }
    }
}
